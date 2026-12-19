using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Dalamud.Plugin.Services;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace AltMate;

internal sealed unsafe partial class AccountDelivery : IDisposable
{
    private enum Step { Idle, Login, Saddle, Bell, Retainers, Travel, Prepare, Trading }
    private readonly Plugin plugin;
    private readonly record struct Sender(ulong Id, string Name);
    private readonly Queue<Sender> donors = new();
    private Sender donor;
    private Step step;
    private HashSet<uint> items = new();
    private ulong recipient;
    private ulong deliveryOrigin;
    private readonly HashSet<ulong> lobbyVerifiedDonors = new();
    private bool connectNextSender;
    private long next, deadline;
    private bool requested, dropOwned, lsOwned, suppressedByUs;
    private FileStream? accountLease, recipientLease;
    private readonly HashSet<ulong> visited = new();
    private ulong selected;
    private bool closing, localReady;
    private string? travelWorld;
    private Dictionary<uint,int> manifest = new(), baseline = new();
    private string nonce = "";
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AltMate");
    internal string Status { get; private set; } = "待機中";
    internal List<string> Report { get; } = new();
    internal bool Running => step != Step.Idle;
    internal sealed record Receiver(ulong ContentId, ulong PlayerObjectId, string CharacterName, string WorldName, uint TerritoryType, float X, float Y, float Z, DateTime Seen);
    private long nextAdvert, nextDiscovery;
    private ulong advertised;
    private Receiver[] receivers = [];
    private bool receiveEnabled;
    internal bool ReceiveEnabled
    {
        get => receiveEnabled;
        set { receiveEnabled = value; if (!value) Withdraw(); }
    }
    private static string AdvertPath(ulong id) => Path.Combine(Folder,$"receiver-{id}.json");
    private void Withdraw()
    {
        if (advertised != 0) File.Delete(AdvertPath(advertised));
        advertised = 0;
        nextAdvert = 0;
    }
    private void Advertise()
    {
        var id = Plugin.PlayerState.ContentId;
        if (advertised != id) Withdraw();
        if (Environment.TickCount64 < nextAdvert) return;
        var player = Plugin.ObjectTable.LocalPlayer!;
        var pos = player.Position;
        Directory.CreateDirectory(Folder);
        WriteAtomic(AdvertPath(id),new Receiver(id,player.GameObjectId,player.Name.TextValue,Plugin.PlayerState.CurrentWorld.Value.Name.ToString(),Plugin.ClientState.TerritoryType,pos.X,pos.Y,pos.Z,DateTime.UtcNow));
        advertised = id;
        nextAdvert = Environment.TickCount64 + 1000;
    }
    internal Receiver[] Receivers()
    {
        if (Environment.TickCount64 >= nextDiscovery)
        {
            nextDiscovery = Environment.TickCount64 + 1000;
            receivers = Directory.Exists(Folder) ? Directory.EnumerateFiles(Folder,"receiver-*.json")
                .Select(Read<Receiver>).OfType<Receiver>()
                .Where(x=>x.ContentId != Plugin.PlayerState.ContentId && DateTime.UtcNow-x.Seen < TimeSpan.FromSeconds(5))
                .OrderBy(x=>x.CharacterName).ToArray() : [];
        }
        return receivers;
    }
    private sealed record Membership(ulong CharacterId, ulong AccountId, string? Name = null, string? World = null);
    private static string MembershipPath(ulong id) => Path.Combine(Folder,$"delivery-account-{id}.json");
    private ulong observedCharacter, observedAccount, senderAccount;
    private long nextObservation;
    internal static ulong LiveAccount()
    {
        var player = Plugin.ObjectTable.LocalPlayer;
        if (!Plugin.ClientState.IsLoggedIn || player == null || player.Address == 0) return 0;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        return native->ContentId == Plugin.PlayerState.ContentId ? native->AccountId : 0;
    }
    private Dictionary<ulong, (string Name, string World)> lobbyCharacters = new();
    private void CaptureLobbyCharacters()
    {
        var lobby = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentLobby.Instance();
        if (lobby == null || lobby->CharaSelectAddonId == 0) return;
        var entries = lobby->LobbyData.CharaSelectEntries;
        if (entries.Count <= 0 || entries.Count > 128) return;
        var batch = new Dictionary<ulong, (string Name, string World)>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i].Value;
            if (entry == null || entry->ContentId == 0 || !entry->IsNotLocked()) continue;
            var name = entry->NameString;
            var world = entry->HomeWorldNameString;
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(world))
                batch[entry->ContentId] = (name,world);
        }
        lobbyCharacters = batch;
    }

    private void ObserveLogin(long now)
    {
        if (now < nextObservation) return;
        nextObservation = now + 2000;
        if (!Plugin.ClientState.IsLoggedIn)
        {
            CaptureLobbyCharacters();
            return;
        }
        var account = LiveAccount();
        var id = Plugin.PlayerState.ContentId;
        if (account == 0 || id == 0) return;
        if (observedCharacter == id && observedAccount == account && lobbyCharacters.Count == 0) return;
        Directory.CreateDirectory(Folder);
        var name = Plugin.PlayerState.CharacterName;
        var world = Plugin.PlayerState.HomeWorld.Value.Name.ToString();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(world)) return;
        WriteAtomic(MembershipPath(id), new Membership(id,account,name,world));
        if (lobbyCharacters.TryGetValue(id, out var anchor) && anchor.Name == name && anchor.World == world)
        {
            foreach (var (cid, row) in lobbyCharacters)
            {
                if (cid == id) continue;
                var existing = Read<Membership>(MembershipPath(cid));
                if (existing != null && existing.AccountId != account) continue;
                WriteAtomic(MembershipPath(cid), new Membership(cid,account,row.Name,row.World));
            }
        }
        lobbyCharacters.Clear();
        observedCharacter = id;
        observedAccount = account;
    }
    internal AccountDelivery(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.Framework.Update += Update;
    }
    private static bool Busy(string ipc) => Plugin.PluginInterface.GetIpcSubscriber<bool>(ipc).InvokeFunc();
    private static bool AutoRetainerLoaded => Plugin.PluginInterface.InstalledPlugins.Any(
        p => p.InternalName == "AutoRetainer" && p.IsLoaded);

    private static bool AutoRetainerState(string method)
    {
        var ipc = Plugin.PluginInterface.GetIpcSubscriber<bool>("AutoRetainer.PluginState." + method);
        if (ipc.HasFunction) return ipc.InvokeFunc();
        if (!AutoRetainerLoaded) return false;
        throw new InvalidOperationException($"AutoRetainerは有効ですが、状態確認（{method}）を利用できません。AutoRetainerの読み込み完了後に再開するか、現在のキャラだけで操作する場合はAutoRetainerを無効にしてください。");
    }

    private static void Action(string ipc) => Plugin.PluginInterface.GetIpcSubscriber<object>(ipc).InvokeAction();
    private static FileStream Lease(string name) => new(Path.Combine(Folder,name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private Sender[] DeliveryRoster(ulong current, ulong to, ulong account)
    {
        var senders = new Dictionary<ulong, Sender>();
        var me = Plugin.PlayerState.CharacterName;
        var home = Plugin.PlayerState.HomeWorld.Value.Name.ToString();
        if (string.IsNullOrWhiteSpace(me) || string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("送り元キャラのホームワールドを読み込み中です");
        senders[current] = new(current, $"{me}@{home}");
        IReadOnlyList<StoredItemRecord>? inventory = null;
        foreach (var path in Directory.EnumerateFiles(Folder,"delivery-account-*.json"))
        {
            var member = Read<Membership>(path);
            if (member == null || member.CharacterId == 0 || member.CharacterId == current ||
                member.CharacterId == to || member.AccountId != account) continue;
            var name = member.Name;
            var world = member.World;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(world))
            {
                inventory ??= plugin.ItemInventory.GetAll();
                var saved = inventory.FirstOrDefault(r => r.OwnerKey == $"character:{member.CharacterId}");
                name = saved?.OwnerName;
                world = saved?.WorldName;
            }
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(world))
                senders[member.CharacterId] = new(member.CharacterId, $"{name}@{world}");
        }
        lobbyVerifiedDonors.Clear();
        var lists = Directory.EnumerateFiles(Folder,"delivery-roster-*-*.json")
            .Select(path => (Parts:Path.GetFileNameWithoutExtension(path).Split('-'), Members:Read<Sender[]>(path) ?? []))
            .Where(list => list.Parts.Length == 4).ToArray();
        var origins = lists.Where(list => list.Members.Any(member => member.Id == current))
            .Select(list => list.Parts[2]).Append(current.ToString()).ToHashSet();
        foreach (var list in lists.Where(list => origins.Contains(list.Parts[2])))
        {
            foreach (var member in list.Members)
            {
                if (member.Id == 0 || member.Id == to || member.Id == current || string.IsNullOrWhiteSpace(member.Name)) continue;
                senders[member.Id] = member;
                lobbyVerifiedDonors.Add(member.Id);
            }
        }
        return senders.Values.OrderBy(c=>c.Name).ToArray();
    }

    internal StoredItemRecord[] SavedStock(uint itemId) => plugin.ItemInventory.Search(itemId.ToString())
        .Where(row => row.StorageKind is ItemStorageKind.Inventory or ItemStorageKind.Saddlebag or ItemStorageKind.Retainer)
        .ToArray();

    private static bool BelongsTo(StoredItemRecord row, Sender character)
    {
        if (row.StorageKind != ItemStorageKind.Retainer) return row.OwnerKey == $"character:{character.Id}";
        var separator = row.OwnerName.IndexOf(" / ", StringComparison.Ordinal);
        return separator > 0 && character.Name == $"{row.OwnerName[..separator]}@{row.WorldName}";
    }

    internal void Start(ulong to, IEnumerable<uint> selectedItems)
    {
        if (Running) return;
        try
        {
            items = selectedItems.ToHashSet();
            if (items.Count == 0 || items.Any(id => !Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(id, out var row) || row.IsUntradable))
                throw new InvalidOperationException("受け渡し可能なアイテムを選択してください");
            var me = Plugin.PlayerState.ContentId;
            if (to == 0) throw new InvalidOperationException("A側で「受取キャラB」を選択してください");
            senderAccount = LiveAccount();
            if (senderAccount == 0) throw new InvalidOperationException("Aのゲーム内アカウント情報の読み込み待ちです");
            if (to == me) throw new InvalidOperationException("送り元自身を受取先に指定できません");
            var receiverMembership = Read<Membership>(MembershipPath(to));
            if (receiverMembership?.CharacterId != to || receiverMembership.AccountId == 0)
                throw new InvalidOperationException("B側も更新して受取確認をオンにしてください");
            if (receiverMembership.AccountId == senderAccount)
                throw new InvalidOperationException("同じゲームアカウントのキャラは同時に受け渡しできません");
            var roster = PlannedSenders(to,items);
            if (roster.Length == 0) throw new InvalidOperationException("対象品の保存済み在庫がある送り元は0キャラです");
            if (!roster.Select(c=>c.Id).SequenceEqual(preview.Select(c=>c.Id)))
                throw new InvalidOperationException("在庫または所属情報が変わりました。対象一覧を更新してください");
            if (!Receivers().Any(x=>x.ContentId == to)) throw new InvalidOperationException("選択したBの受取待機が確認できません");
            if (Busy("Dropbox.IsBusy") || AutoRetainerState("GetMultiModeStatus") || Busy("Lifestream.IsBusy"))
                throw new InvalidOperationException("Dropbox・AutoRetainerマルチモード・Lifestreamを待機状態にしてください");
            Directory.CreateDirectory(Folder);
            accountLease = Lease($"automation-account-{senderAccount}.lock");
            recipientLease = Lease($"trade-recipient-{to}.lock");
            recipient = to;
            deliveryOrigin = me;
            Report.Clear();
            Report.Add($"送り元 {roster.Length} 人：{string.Join("、", roster.Select(c => c.Name))}");
            donors.Clear();
            foreach (var c in roster) donors.Enqueue(c);
            BeginDonor();
        }
        catch (Exception ex) { Stop(ex.Message); }
    }
    private void Enter(Step value, string message, int seconds = 150)
    {
        mismatchSince = 0;
        step = value;
        requested = false;
        deadline = Environment.TickCount64 + seconds * 1000L;
        Status = $"{donor.Name} — {message}";
    }
    private void BeginDonor()
    {
        ClearResumeFile();
        if (donors.Count == 0) { AuditInventory("全対象キャラの処理完了"); step = Step.Idle; Stop("全対象キャラの処理完了"); return; }
        auditWorld = null;
        teleportTerritory = 0;
        donor = donors.Dequeue();
        activeResumeFile = ResumePath(donor.Id);
        connectNextSender = false;
        pendingKey = 0;
        confirmedBags = null;
        visited.Clear();
        selected = 0;
        closing = false;
        manifest.Clear();
        baseline.Clear();
        travelWorld = null;
        Enter(Step.Login,"キャラクター切替待ち",300);
    }
    private void Update(IFramework framework)
    {
        var now = Environment.TickCount64;
        if (discoveryActive)
        {
            if (now >= nextDiscoveryTick)
            {
                nextDiscoveryTick = now + 750;
                try { TickDiscovery(now); } catch (Exception ex) { FinishDiscovery(ex.Message); }
            }
            return;
        }
        try { ObserveLogin(now); }
        catch (IOException) { /* Retry on the next observation. */ }
        catch (UnauthorizedAccessException) { /* Storage may be temporarily unavailable. */ }
        if ((!ReceiveEnabled && !Running) || now < next) return;
        next = now + (queueScan != null ? 100 : 500);
        try
        {
            localReady = Plugin.ClientState.IsLoggedIn && Plugin.PlayerState.IsLoaded &&
                Plugin.ObjectTable.LocalPlayer != null && !Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51);
            if (ReceiveEnabled && localReady) { Advertise(); UpdateReceipt(); }
            else if (advertised != 0) Withdraw();
            if (!Running) return;
            if (localReady && auditWorld != null && Plugin.PlayerState.ContentId == donor.Id &&
                Plugin.PlayerState.CurrentWorld.Value.Name.ToString() == auditWorld && BagReady())
            {
                AuditInventory("ワールド移動後",auditWorld);
                auditWorld = null;
            }
            if (now > deadline) throw new InvalidOperationException(Status + "：時間切れ");
            if (!localReady)
            {
                if (step == Step.Login && connectNextSender && !Plugin.ClientState.IsLoggedIn &&
                    !Busy("Lifestream.IsBusy") && Busy("Lifestream.CanAutoLogin"))
                {
                    var parts = donor.Name.Split('@');
                    if (parts.Length != 2 || !Plugin.PluginInterface.GetIpcSubscriber<string,string,bool>("Lifestream.ConnectAndLogin").InvokeFunc(parts[0],parts[1]))
                        throw new InvalidOperationException("次の送り元へのログインを開始できません");
                    connectNextSender = false;
                    lsOwned = true;
                }
                return;
            }
            if (Plugin.Condition.Any(ConditionFlag.InCombat, ConditionFlag.Unconscious, ConditionFlag.BoundByDuty))
                throw new InvalidOperationException("戦闘中・戦闘不能・コンテンツ中のため停止");
            if (step == Step.Login)
            {
                if (Plugin.PlayerState.ContentId == donor.Id)
                {
                    var actual = LiveAccount();
                    if (actual == 0) return;
                    if (actual != senderAccount && (donor.Id == deliveryOrigin || !lobbyVerifiedDonors.Contains(donor.Id))) throw new InvalidOperationException("送り元の所属が変わったため回収を停止しました");
                    Enter(Step.Saddle,"チョコボかばんから回収");
                }
                else if (!AutoRetainerLoaded)
                {
                    if (!requested && !Busy("Lifestream.IsBusy"))
                    {
                        var logout = Plugin.PluginInterface.GetIpcSubscriber<int>("Lifestream.Logout");
                        if (logout.HasFunction && Plugin.PluginInterface.GetIpcSubscriber<string,string,bool>("Lifestream.ConnectAndLogin").HasFunction)
                        {
                            logout.InvokeFunc();
                            requested = connectNextSender = lsOwned = true;
                            Status = $"{donor.Name} — Lifestreamでキャラ切替中";
                        }
                        else Status = $"{donor.Name} — 手動ログイン待ち";
                    }
                }
                else if (!requested && !AutoRetainerState("IsBusy"))
                {
                    if (!Plugin.CommandManager.ProcessCommand($"/autoretainer relog {donor.Name}")) throw new InvalidOperationException("キャラ切替失敗");
                    requested = true;
                }
                return;
            }
            if (Plugin.PlayerState.ContentId != donor.Id) throw new InvalidOperationException("処理中にキャラが変わりました");
            switch (step)
            {
                case Step.Saddle: CollectSaddle(); break;
                case Step.Bell: ApproachBell(); break;
                case Step.Retainers: CollectRetainers(); break;
                case Step.Travel: if (trialWorld != null) VerifyTrialTravel(); else ApproachRecipient(); break;
                case Step.Prepare: PrepareTrade(); break;
                case Step.Trading: VerifyTrade(); break;
            }
        }
        catch (Exception ex) { Stop(ex.Message); }
    }

    private void Collected()
    {
        if (Plugin.Condition[ConditionFlag.OccupiedSummoningBell] || !BagReady()) return;
        VerifyCollectedBags("呼び鈴を閉じた後");
        AuditInventory("呼び鈴終了後の照合完了");
        RestoreRetainer();
        if (trialWorld != null)
        {
            if (trialKey == 0) { Stop("テスト対象品はリテイナーにありませんでした"); return; }
            Enter(Step.Travel,"1個取り出し確認済み。ワールド移動",360);
            return;
        }
        manifest = BagCounts(items);
        if (manifest.Count == 0)
        {
            Report.Add(donor.Name + "：対象品なし");
            BeginDonor();
            return;
        }
        Enter(Step.Travel,"Bの現在地へ移動",360);
    }
    private IPlayerCharacter? TargetB()
    {
        var peer = Receivers().FirstOrDefault(x => x.ContentId == recipient);
        if (peer == null || peer.TerritoryType != Plugin.ClientState.TerritoryType ||
            peer.WorldName != Plugin.PlayerState.CurrentWorld.Value.Name.ToString()) return null;
        return Plugin.ObjectTable.PlayerObjects.OfType<IPlayerCharacter>().FirstOrDefault(x => x.GameObjectId == peer.PlayerObjectId &&
            x.Name.TextValue == peer.CharacterName && x.IsTargetable);
    }
    private void ApproachRecipient()
    {
        if (Busy("Lifestream.IsBusy")) return;
        if (!BagReady()) return;
        VerifyCollectedBags("Bへの移動前後");
        lsOwned = false;
        var b = Receivers().FirstOrDefault(x => x.ContentId == recipient);
        if (b == null) { Status = $"{donor.Name} — Bのオンライン情報待ち"; return; }
        if (b.WorldName != Plugin.PlayerState.CurrentWorld.Value.Name.ToString())
        {
            if (travelWorld == b.WorldName) return;
            ChangeDeliveryWorld(b.WorldName);
            travelWorld = b.WorldName;
            lsOwned = true;
            return;
        }
        if (b.TerritoryType != Plugin.ClientState.TerritoryType)
        {
            TeleportTo(b.TerritoryType);
            return;
        }
        var target = TargetB();
        var destination = target?.Position ?? new Vector3(b.X,b.Y,b.Z);
        if (!Walk(destination,2.5f) || target == null) return;
        nonce = Guid.NewGuid().ToString("N");
        WriteAtomic(RequestPath(recipient),new ReceiptRequest(nonce, donor.Id, Plugin.ObjectTable.LocalPlayer!.GameObjectId, recipient, items.ToArray(), DateTime.UtcNow));
        Enter(Step.Prepare,"B側の受取準備を確認");
    }
    private void TeleportTo(uint territory)
    {
        var now = Environment.TickCount64;
        if (teleportTerritory != territory)
        {
            teleportTerritory = territory;
            teleportStarted = now;
            nextTeleport = 0;
        }
        if (now < nextTeleport) return;
        nextTeleport = now + 2500;
        var list = Plugin.DeliveryAetherytes;
        var destination = list.FirstOrDefault(a => a.TerritoryId == territory && a.AetheryteData.Value.IsAetheryte);
        var name = Plugin.DataManager.GetExcelSheet<TerritoryType>().GetRow(territory).PlaceName.Value.Name.ToString();
        var detail = destination == null ? $"Aのテレポ一覧に目的地なし（一覧{list.Length}件）" :
            $"テレポ受付・到着待ち（エーテライト{destination.AetheryteId}）";
        Status = $"{donor.Name} — {name}：{detail}";
        if (now - teleportStarted > 45000) throw new InvalidOperationException(Status + "：時間切れ");
        if (destination == null || Plugin.Condition[ConditionFlag.Casting]) return;
        if (Plugin.PluginInterface.GetIpcSubscriber<uint,byte,bool>("Lifestream.Teleport").InvokeFunc(destination.AetheryteId,destination.SubIndex))
        {
            lsOwned = true;
            nextTeleport = now + 15000;
        }
    }
    private sealed record ReceiptRequest(string Nonce, ulong From, ulong FromObjectId, ulong To, uint[] Items, DateTime Created);
    private sealed record Receipt(string Nonce, Dictionary<uint,int> Counts, DateTime Seen);
    private static string RequestPath(ulong id) => Path.Combine(Folder,$"delivery-{id}.request");
    private static string ReceiptPath(ulong id) => Path.Combine(Folder,$"delivery-{id}.receipt");
    private static void WriteAtomic<T>(string path,T value)
    {
        var tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(value));
        File.Move(tmp,path,true);
    }
    private static T? Read<T>(string path) where T:class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (IOException) { return null; }
    }
    private void UpdateReceipt()
    {
        var id = Plugin.PlayerState.ContentId;
        var req = Read<ReceiptRequest>(RequestPath(id));
        if (req == null || req.To != id || DateTime.UtcNow - req.Created > TimeSpan.FromMinutes(15) ||
            !Plugin.ObjectTable.PlayerObjects.Any(x=>x.GameObjectId == req.FromObjectId && Vector3.Distance(x.Position,Plugin.ObjectTable.LocalPlayer!.Position)<5f)) return;
        if (!BagReady()) return;
        WriteAtomic(ReceiptPath(id),new Receipt(req.Nonce,BagCounts(req.Items.ToHashSet()),DateTime.UtcNow));
    }
    private Receipt? CurrentReceipt()
    {
        var receipt = Read<Receipt>(ReceiptPath(recipient));
        return receipt?.Nonce == nonce && DateTime.UtcNow - receipt.Seen < TimeSpan.FromSeconds(4) ? receipt : null;
    }
    private bool IsClose(IPlayerCharacter? b) => b != null && Vector3.Distance(b.Position,Plugin.ObjectTable.LocalPlayer!.Position) < 4f;
    private long mismatchSince;
    private void PrepareTrade()
    {
        var b = TargetB();
        if (!IsClose(b)) throw new InvalidOperationException("Bがトレード範囲外です");
        var receipt = CurrentReceipt();
        if (receipt == null) return;
        if (Busy("Dropbox.IsBusy")) throw new InvalidOperationException("Dropboxは使用中です");
        if (!BagReady()) { Status = $"{donor.Name} — B到着、所持品の読み込み待ち"; return; }
        var live = BagCounts(items);
        if (manifest.Count != live.Count || manifest.Any(p=>live.GetValueOrDefault(p.Key)!=p.Value))
        {
            var now = Environment.TickCount64;
            if (mismatchSince == 0)
            {
                mismatchSince = now;
                AuditInventory("B到着時の数量不一致");
            }
            Status = $"{donor.Name} — B到着、回収時の数量と再照合中";
            if (now - mismatchSince < 10000) return;
            var differences = manifest.Keys.Union(live.Keys)
                .Where(k=>manifest.GetValueOrDefault(k)!=live.GetValueOrDefault(k))
                .Select(k=>$"{Plugin.DataManager.GetExcelSheet<Item>().GetRow(k % Hq).Name}{(k >= Hq ? " HQ" : "")} {manifest.GetValueOrDefault(k)}→{live.GetValueOrDefault(k)}");
            throw new InvalidOperationException("B到着時に所持数不一致（回収時→現在）：" + string.Join("、",differences));
        }
        mismatchSince = 0;
        if (!CheckEmptyQueue()) return;
        baseline = receipt.Counts;
        Plugin.TargetManager.Target = b;
        Plugin.TargetManager.FocusTarget = b;
        if (Plugin.TargetManager.FocusTarget?.GameObjectId != b!.GameObjectId) throw new InvalidOperationException("Bをフォーカスできません");
        dropOwned = true;
        foreach (var (key,count) in manifest) SetQuantity(key,count);
        Action("Dropbox.BeginTradingQueue");
        Enter(Step.Trading,"Dropboxで取引中。双方の所持数を照合",600);
    }
    private void VerifyTrade()
    {
        var busy = Busy("Dropbox.IsBusy");
        var b = TargetB();
        if (!IsClose(b) || Plugin.TargetManager.FocusTarget?.GameObjectId != b!.GameObjectId)
            throw new InvalidOperationException("取引相手の確認に失敗");
        if (busy) return;
        var receipt = CurrentReceipt();
        if (receipt == null || !BagReady()) return;
        var left = BagCounts(items);
        if (manifest.All(p=>left.GetValueOrDefault(p.Key)==0 &&
            receipt.Counts.GetValueOrDefault(p.Key)-baseline.GetValueOrDefault(p.Key)==p.Value))
        {
            CloseDropbox();
            ClearReceipt();
            Report.Add($"{donor.Name}：Bへ {manifest.Values.Sum()}個 受け渡し完了");
            BeginDonor();
        }
        else Status = $"{donor.Name} — 受け渡し確認待ち（Aの残り {left.Values.Sum()}個）";
    }
    private const uint Hq = 1_000_000;
    private static void SetQuantity(uint key,int count) => Plugin.PluginInterface
        .GetIpcSubscriber<uint,bool,int,object>("Dropbox.SetItemQuantity").InvokeAction(key % Hq,key >= Hq,count);
    private void CloseDropbox()
    {
        if (!dropOwned) return;
        if (Busy("Dropbox.IsBusy")) Action("Dropbox.Stop");
        foreach (var key in manifest.Keys) SetQuantity(key,0);
        dropOwned = false;
    }
    private void ClearReceipt()
    {
        if (nonce.Length != 0 && Read<ReceiptRequest>(RequestPath(recipient))?.Nonce == nonce)
            File.Delete(RequestPath(recipient));
        nonce = "";
    }
    private void RestoreRetainer()
    {
        if (!suppressedByUs) return;
        Plugin.PluginInterface.GetIpcSubscriber<bool,object>("AutoRetainer.SetSuppressed").InvokeAction(false);
        suppressedByUs = false;
    }
    internal void Stop(string reason = "手動停止")
    {
        if (Running) AuditInventory("停止", reason);
        if (Running && donor.Id != 0 && trialWorld == null)
        {
            try { SaveResume(); }
            catch (Exception ex) { Plugin.Log.Warning(ex,"Could not save delivery resume state"); reason += "（再開情報の保存失敗）"; }
        }
        queueScan?.Dispose();
        queueScan = null;
        Status = reason;
        if (Running) Report.Add($"{donor.Name}：{reason}");
        step = Step.Idle;
        trialWorld = null;
        trialKey = 0;
        trialNumeric = false;
        foreach (var cleanup in new System.Action[]{CloseDropbox, ClearReceipt, StopWalk, RestoreRetainer, StopTravel})
            try { cleanup(); } catch (Exception ex) { Plugin.Log.Warning(ex,"Delivery cleanup failed"); }
        accountLease?.Dispose(); accountLease = null;
        recipientLease?.Dispose(); recipientLease = null;
    }
    private void StopTravel()
    {
        if (lsOwned && Busy("Lifestream.IsBusy")) Action("Lifestream.Abort");
        lsOwned = false;
    }
    public void Dispose()
    {
        if (discoveryActive) FinishDiscovery("名簿確認を停止");
        Plugin.Framework.Update -= Update;
        Withdraw();
        Stop();
    }
}
