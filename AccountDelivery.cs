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
    private readonly Queue<SubmarineCycle.Character> donors = new();
    private SubmarineCycle.Character donor;
    private Step step;
    private HashSet<uint> items = new();
    private ulong recipient;
    private long next, deadline;
    private bool requested, dropOwned, lsOwned, suppressedByUs;
    private FileStream? accountLease, recipientLease;
    private readonly HashSet<ulong> visited = new();
    private ulong selected;
    private bool closing, localReady;
    private uint travelZone;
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
    private sealed record Membership(ulong CharacterId, ulong AccountId);
    private static string MembershipPath(ulong id) => Path.Combine(Folder,$"delivery-account-{id}.json");
    private ulong observedCharacter, observedAccount, senderAccount;
    private long nextObservation;
    private static ulong LiveAccount()
    {
        var player = Plugin.ObjectTable.LocalPlayer;
        if (!Plugin.ClientState.IsLoggedIn || player == null || player.Address == 0) return 0;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        return native->ContentId == Plugin.PlayerState.ContentId ? native->AccountId : 0;
    }
    private void ObserveLogin(long now)
    {
        if (now < nextObservation) return;
        nextObservation = now + 2000;
        var account = LiveAccount();
        var id = Plugin.PlayerState.ContentId;
        if (account == 0 || id == 0 || (observedCharacter == id && observedAccount == account)) return;
        Directory.CreateDirectory(Folder);
        WriteAtomic(MembershipPath(id), new Membership(id,account));
        observedCharacter = id;
        observedAccount = account;
    }
    internal AccountDelivery(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.Framework.Update += Update;
    }
    private static bool Busy(string ipc) => Plugin.PluginInterface.GetIpcSubscriber<bool>(ipc).InvokeFunc();
    private static void Action(string ipc) => Plugin.PluginInterface.GetIpcSubscriber<object>(ipc).InvokeAction();
    private static FileStream Lease(string name) => new(Path.Combine(Folder,name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private static SubmarineCycle.Character[] DeliveryRoster(ulong current)
    {
        if (current == 0) throw new InvalidOperationException("送り元キャラのログイン情報を読み込み中です");
        var roster = SubmarineCycle.GetConfirmedCharacters(current, out _);
        if (roster.Any(c => c.Id == current)) return roster;

        // The live IPC may be unavailable while AutoRetainer still has a saved registration.
        var parent = Plugin.PluginInterface.ConfigDirectory.Parent;
        var path = Path.Combine(parent?.FullName ?? "", "AutoRetainer", "DefaultConfig.json");
        if (parent == null || !File.Exists(path))
            throw new InvalidOperationException("AutoRetainerの名簿を取得できず、保存済みの登録情報も見つかりません");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = JsonDocument.Parse(stream);
        if (!document.RootElement.TryGetProperty("OfflineData", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("AutoRetainerの保存データにキャラ名簿がありません");
        var characters = new Dictionary<ulong, SubmarineCycle.Character>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("CID", out var cid) || !ulong.TryParse(cid.ToString(), out var id) || id == 0 ||
                !row.TryGetProperty("ServiceAccount", out var slot) || !int.TryParse(slot.ToString(), out var account) || account < 0 ||
                !row.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()) ||
                !row.TryGetProperty("World", out var world) || world.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(world.GetString())) continue;
            characters[id] = new(id, $"{name.GetString()}@{world.GetString()}", account);
        }
        if (!characters.TryGetValue(current, out var me))
            throw new InvalidOperationException("操作中の送り元がAutoRetainerの保存済み登録名簿に見つかりません");
        return characters.Values.Where(c => c.Account == me.Account).OrderByDescending(c => c.Id == current).ThenBy(c => c.Name).ToArray();
    }

    internal StoredItemRecord[] SavedStock(uint itemId) => plugin.ItemInventory.Search(itemId.ToString())
        .Where(row => row.StorageKind is ItemStorageKind.Inventory or ItemStorageKind.Saddlebag or ItemStorageKind.Retainer)
        .ToArray();

    private static bool BelongsTo(StoredItemRecord row, SubmarineCycle.Character character)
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
            var roster = DeliveryRoster(me);
            if (to == 0) throw new InvalidOperationException("A側で「受取キャラB」を選択してください");
            senderAccount = LiveAccount();
            if (senderAccount == 0) throw new InvalidOperationException("Aのゲーム内アカウント情報の読み込み待ちです");
            if (to == me) throw new InvalidOperationException("送り元自身を受取先に指定できません");
            var receiverMembership = Read<Membership>(MembershipPath(to));
            if (receiverMembership?.CharacterId != to || receiverMembership.AccountId == 0)
                throw new InvalidOperationException("B側も更新して受取確認をオンにしてください");
            if (receiverMembership.AccountId == senderAccount)
                throw new InvalidOperationException("同じゲームアカウントのキャラは同時に受け渡しできません");
            var skipped = 0;
            roster = roster.Where(c =>
            {
                if (c.Id == me) return true;
                if (c.Id == to) return false;
                var member = Read<Membership>(MembershipPath(c.Id));
                if (member?.CharacterId == c.Id) return member.AccountId == senderAccount;
                skipped++;
                return false;
            }).ToArray();
            if (!Receivers().Any(x=>x.ContentId == to)) throw new InvalidOperationException("選択したBの受取待機が確認できません");
            if (Busy("Dropbox.IsBusy") || Busy("AutoRetainer.PluginState.GetMultiModeStatus") || Busy("Lifestream.IsBusy"))
                throw new InvalidOperationException("Dropbox・AutoRetainerマルチモード・Lifestreamを待機状態にしてください");
            Directory.CreateDirectory(Folder);
            accountLease = Lease($"submarine-cycle-{roster[0].Account}.lock");
            recipientLease = Lease($"trade-recipient-{to}.lock");
            recipient = to;
            Report.Clear();
            if (skipped > 0) Report.Add($"所属未確認の登録キャラ {skipped} 人を除外。対象にするには更新後に各キャラで一度ログインしてください。");
            donors.Clear();
            var stock = items.SelectMany(SavedStock).ToArray();
            foreach (var c in roster.OrderByDescending(c => c.Id == me)
                         .ThenByDescending(c => stock.Any(row => BelongsTo(row, c))))
                donors.Enqueue(c);
            BeginDonor();
        }
        catch (Exception ex) { Stop(ex.Message); }
    }
    private void Enter(Step value, string message, int seconds = 150)
    {
        step = value;
        requested = false;
        deadline = Environment.TickCount64 + seconds * 1000L;
        Status = $"{donor.Name} — {message}";
    }
    private void BeginDonor()
    {
        if (donors.Count == 0) { step = Step.Idle; Stop("全対象キャラの処理完了"); return; }
        donor = donors.Dequeue();
        pendingKey = 0;
        visited.Clear();
        selected = 0;
        closing = false;
        manifest.Clear();
        baseline.Clear();
        travelZone = 0;
        travelWorld = null;
        Enter(Step.Login,"キャラクター切替待ち",300);
    }
    private void Update(IFramework framework)
    {
        var now = Environment.TickCount64;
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
            if (now > deadline) throw new InvalidOperationException(Status + "：時間切れ");
            if (!localReady) return;
            if (Plugin.Condition.Any(ConditionFlag.InCombat, ConditionFlag.Unconscious, ConditionFlag.BoundByDuty))
                throw new InvalidOperationException("戦闘中・戦闘不能・コンテンツ中のため停止");
            if (step == Step.Login)
            {
                if (Plugin.PlayerState.ContentId == donor.Id)
                {
                    var actual = LiveAccount();
                    if (actual == 0) return;
                    if (actual != senderAccount) throw new InvalidOperationException("送り元の所属が変わったため回収を停止しました");
                    Enter(Step.Saddle,"チョコボかばんから回収");
                }
                else if (!requested && !Busy("AutoRetainer.PluginState.IsBusy"))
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
                case Step.Travel: ApproachRecipient(); break;
                case Step.Prepare: PrepareTrade(); break;
                case Step.Trading: VerifyTrade(); break;
            }
        }
        catch (Exception ex) { Stop(ex.Message); }
    }

    private void Collected()
    {
        RestoreRetainer();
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
        lsOwned = false;
        var b = Receivers().FirstOrDefault(x => x.ContentId == recipient);
        if (b == null) { Status = $"{donor.Name} — Bのオンライン情報待ち"; return; }
        if (b.WorldName != Plugin.PlayerState.CurrentWorld.Value.Name.ToString())
        {
            if (travelWorld == b.WorldName) return;
            if (!Plugin.PluginInterface.GetIpcSubscriber<string,bool>("Lifestream.ChangeWorld").InvokeFunc(b.WorldName))
                throw new InvalidOperationException("Bのワールドへ移動できません");
            travelWorld = b.WorldName;
            lsOwned = true;
            return;
        }
        if (b.TerritoryType != Plugin.ClientState.TerritoryType)
        {
            if (travelZone == b.TerritoryType) return;
            TeleportTo(b.TerritoryType);
            travelZone = b.TerritoryType;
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
        foreach (var a in Plugin.DataManager.GetExcelSheet<Aetheryte>().Where(a => a.IsAetheryte && a.Territory.RowId == territory))
        {
            if (!Plugin.PluginInterface.GetIpcSubscriber<uint,byte,bool>("Lifestream.Teleport").InvokeFunc(a.RowId,0)) continue;
            lsOwned = true;
            return;
        }
        throw new InvalidOperationException("目的地に直接テレポできません。到達可能なエーテライトのあるエリアで待ち合わせてください");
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
    private void PrepareTrade()
    {
        var b = TargetB();
        if (!IsClose(b)) throw new InvalidOperationException("Bがトレード範囲外です");
        var receipt = CurrentReceipt();
        if (receipt == null) return;
        if (Busy("Dropbox.IsBusy")) throw new InvalidOperationException("Dropboxは使用中です");
        var live = BagCounts(items);
        if (manifest.Count != live.Count || manifest.Any(p=>live.GetValueOrDefault(p.Key)!=p.Value))
            throw new InvalidOperationException("回収後に所持数が変わりました");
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
        queueScan?.Dispose();
        queueScan = null;
        Status = reason;
        if (Running) Report.Add($"{donor.Name}：{reason}");
        step = Step.Idle;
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
        Plugin.Framework.Update -= Update;
        Withdraw();
        Stop();
    }
}
