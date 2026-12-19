using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AltMate;

internal sealed unsafe partial class AccountDelivery
{
    private static readonly InventoryType[] bags = [InventoryType.Inventory1,InventoryType.Inventory2,InventoryType.Inventory3,InventoryType.Inventory4,InventoryType.Crystals];
    private static readonly InventoryType[] saddle = [InventoryType.SaddleBag1,InventoryType.SaddleBag2,InventoryType.PremiumSaddleBag1,InventoryType.PremiumSaddleBag2];
    private static readonly InventoryType[] retainers = [InventoryType.RetainerPage1,InventoryType.RetainerPage2,InventoryType.RetainerPage3,InventoryType.RetainerPage4,InventoryType.RetainerPage5,InventoryType.RetainerPage6,InventoryType.RetainerPage7,InventoryType.RetainerCrystals];
    private static InventoryContainer* Container(InventoryType t) => InventoryManager.Instance()->GetInventoryContainer(t);
    private static bool Loaded(InventoryType t) => Container(t) != null && Container(t)->IsLoaded;
    private static bool BagReady() => InventoryManager.Instance()!=null && bags.All(Loaded);
    private static uint Key(InventoryItem* slot) => slot->ItemId + (slot->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) ? Hq : 0);
    private static Dictionary<uint,int> BagCounts(HashSet<uint> ids)
    {
        Dictionary<uint,int> counts = new();
        foreach (var type in bags)
        {
            if (!Loaded(type)) throw new InvalidOperationException("所持品読み込み待ち");
            var container = Container(type);
            for (int i=0;i<container->Size;i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->Quantity == 0 || !ids.Contains(slot->ItemId)) continue;
                var key = Key(slot);
                counts[key] = counts.GetValueOrDefault(key) + (int)slot->Quantity;
            }
        }
        return counts;
    }
    internal static Dictionary<uint,int>? CurrentMaterialCounts(HashSet<uint> ids)
    {
        if (!BagReady()) return null;
        var counts = BagCounts(ids);
        return ids.ToDictionary(id => id, id => counts.GetValueOrDefault(id) + counts.GetValueOrDefault(id + Hq));
    }

    private readonly Dictionary<(ulong Retainer, InventoryType Source, ushort Slot, uint Key), int> failedWithdrawals = new();
    private uint pendingKey;
    private int expected;
    private InventoryType pendingSource;
    private ushort pendingSlot;
    private ulong pendingRetainer;
    private int pendingQuantity;
    private int expectedSourceTotal;
    private static int SourceCount(IEnumerable<InventoryType> sources, uint key)
    {
        int total = 0;
        foreach (var type in sources)
        {
            var storage = Container(type);
            for (int i=0;i<storage->Size;i++)
            {
                var slot = storage->GetInventorySlot(i);
                if (slot != null && Key(slot)==key) total += (int)slot->Quantity;
            }
        }
        return total;
    }
    private long pendingUntil, matchingSince;
    private Dictionary<uint,int>? confirmedBags;
    private void VerifyCollectedBags(string stage)
    {
        if (confirmedBags == null) return;
        var live = BagCounts(items);
        if (!live.OrderBy(p=>p.Key).SequenceEqual(confirmedBags.OrderBy(p=>p.Key)))
        {
            AuditInventory("回収後の数量不一致",stage);
            var changes = confirmedBags.Keys.Union(live.Keys)
                .Where(k => confirmedBags.GetValueOrDefault(k) != live.GetValueOrDefault(k))
                .Select(k => $"{Plugin.DataManager.GetExcelSheet<Item>().GetRow(k % Hq).Name}{(k >= Hq ? " HQ" : "")} {confirmedBags.GetValueOrDefault(k)}→{live.GetValueOrDefault(k)}");
            var message = $"{stage}で所持数が変わりました（{string.Join("、",changes)}）";
            if (trialWorld != null) throw new InvalidOperationException(message);
            Report.Add($"{donor.Name}：{message}。現在の所持数で続行");
            confirmedBags = live;
            if (step is Step.Travel or Step.Prepare) manifest = new(live);
        }
    }
    private bool Transfer(IEnumerable<InventoryType> sources)
    {
        if (!BagReady()) return false;
        var counts = BagCounts(items);
        if (pendingKey != 0)
        {
            if (!Loaded(pendingSource) || pendingRetainer != 0 && pendingRetainer != selected)
                throw new InvalidOperationException("回収確認中に保管先が変わりました");
            var oldSlot = Container(pendingSource)->GetInventorySlot(pendingSlot);
            var remaining = oldSlot != null && Key(oldSlot)==pendingKey ? (int)oldSlot->Quantity : 0;
            var now = Environment.TickCount64;
            if (trialNumeric && now <= pendingUntil)
            {
                var numeric = SubmarineCycle.ReadyAddon("InputNumeric");
                if (numeric != null)
                {
                    if (oldSlot == null || Key(oldSlot)!=pendingKey || remaining != expectedSlotRemaining+1)
                        throw new InvalidOperationException("数量指定前に取り出し元が変わりました");
                    trialNumeric = false;
                    numeric->FireCallbackInt(1);
                }
            }

            if (remaining != expectedSlotRemaining || SourceCount(sources,pendingKey) != expectedSourceTotal ||
                counts.GetValueOrDefault(pendingKey) != expected)
            {
                matchingSince = 0;
                if (now > pendingUntil)
                {
                    var owned = counts.GetValueOrDefault(pendingKey);
                    var unchanged = remaining == expectedSlotRemaining + pendingQuantity &&
                        owned == expected - pendingQuantity &&
                        SourceCount(sources,pendingKey) == expectedSourceTotal + pendingQuantity;
                    if (!unchanged || pendingRetainer == 0 || trialWorld != null)
                        throw new InvalidOperationException($"取り出しを確認できません（元スロット残り{remaining}・所持{owned}/{expected}）");
                    var id = (pendingRetainer, pendingSource, pendingSlot, pendingKey);
                    var failures = failedWithdrawals.GetValueOrDefault(id) + 1;
                    failedWithdrawals[id] = failures;
                    var name = Plugin.DataManager.GetExcelSheet<Item>().GetRow(pendingKey % Hq).Name;
                    var action = failures == 1 ? "再試行" : "未回収として続行";
                    var detail = $"{name}{(pendingKey >= Hq ? " HQ" : "")} ×{pendingQuantity}（{pendingSource}[{pendingSlot}]）";
                    AuditInventory("取り出し未反映：" + action,detail);
                    if (failures > 1) Report.Add($"{donor.Name}：未回収 {detail}");
                    pendingKey = 0;
                }
                return false;
            }
            if (matchingSince == 0) matchingSince = now;
            if (now-matchingSince < 1500) return false;
            AuditInventory("取り出し両側照合", $"{pendingSource}[{pendingSlot}] key={pendingKey} 移動数={pendingQuantity} 元残数={remaining}");
            failedWithdrawals.Remove((pendingRetainer,pendingSource,pendingSlot,pendingKey));
            confirmedBags![pendingKey] = expected;
            if (trialWorld != null) trialKey = pendingKey;
            pendingKey = 0;
        }
        confirmedBags ??= new(counts);
        VerifyCollectedBags("次の回収前");
        if (trialWorld != null && trialKey != 0) return true;
        foreach (var type in sources)
        {
            var source = Container(type);
            for (ushort i=0;i<source->Size;i++)
            {
                var slot = source->GetInventorySlot(i);
                if (slot == null || slot->Quantity == 0 || !items.Contains(slot->ItemId)) continue;
                if (failedWithdrawals.GetValueOrDefault((selected,type,i,Key(slot))) >= 2) continue;
                var stackSize = Plugin.DataManager.GetExcelSheet<Item>().GetRow(slot->ItemId).StackSize;
                var quantity = trialWorld == null ? (int)slot->Quantity : 1;
                foreach (var dest in bags)
                {
                    bool crystal = slot->ItemId is >= 2 and <= 19;
                    if ((dest == InventoryType.Crystals) != crystal) continue;
                    var bag = Container(dest);
                    for (ushort j=0;j<bag->Size;j++)
                    {
                        var other = bag->GetInventorySlot(j);
                        if (other == null || (crystal && other->ItemId != slot->ItemId) ||
                            (other->ItemId != 0 && (Key(other)!=Key(slot) || other->Quantity + quantity > stackSize))) continue;
                        pendingKey = Key(slot);
                        expected = counts.GetValueOrDefault(pendingKey) + quantity;
                        pendingSource = type;
                        pendingSlot = i;
                        pendingQuantity = quantity;
                        expectedSlotRemaining = (int)slot->Quantity - quantity;
                        expectedSourceTotal = SourceCount(sources,pendingKey) - pendingQuantity;
                        pendingUntil = Environment.TickCount64 + 15000;
                        matchingSince = 0;
                        pendingRetainer = Array.IndexOf(retainers,type)>=0 ? selected : 0;
                        AuditInventory("取り出し前",$"{type}[{i}] key={pendingKey} 数量={pendingQuantity} retainer={pendingRetainer}");
                        if (pendingRetainer != 0)
                        {
                            var agent = (AgentRetainer*)AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
                            var manager = RetainerManager.Instance();
                            var active = manager == null ? null : manager->GetActiveRetainer();
                            if (agent == null || !agent->IsAgentActive() || active == null || active->RetainerId != selected)
                                throw new InvalidOperationException("取り出し元のリテイナーを確認できません");
                            // AgentRetainer's context command for retrieving the entire stack.
                            const ulong retrieveFromRetainer = 0;
                            const ulong retrieveQuantity = 3;
                            if (SubmarineCycle.ReadyAddon("InputNumeric") != null)
                                throw new InvalidOperationException("数量入力がすでに開いています");
                            trialNumeric = trialWorld != null && expectedSlotRemaining > 0;
                            agent->InventoryContextEvent.HandleCallback(i,type,0,trialNumeric ? retrieveQuantity : retrieveFromRetainer);
                        }
                        else InventoryManager.Instance()->MoveItemSlot(type,i,dest,j);
                        return false;
                    }
                }
                throw new InvalidOperationException("対象スタックを収納できる所持品枠がありません");
            }
        }
        return true;
    }
    private bool collectionStoresKnown, collectSavedSaddle;
    private readonly HashSet<ulong> collectionRetainers = new();
    private void ReadCollectionStores()
    {
        if (collectionStoresKnown) return;
        collectSavedSaddle = false;
        collectionRetainers.Clear();
        foreach (var id in items)
        {
            if (deliveryBudget != null && deliveryBudget.GetValueOrDefault(id) <= 0) continue;
            foreach (var row in SavedStock(id))
            {
                if (row.ItemId != id || row.Quantity <= 0 || !BelongsTo(row,donor)) continue;
                if (row.StorageKind == ItemStorageKind.Saddlebag) collectSavedSaddle = true;
                if (row.StorageKind == ItemStorageKind.Retainer && row.OwnerKey.StartsWith("retainer:",StringComparison.Ordinal) &&
                    ulong.TryParse(row.OwnerKey.AsSpan("retainer:".Length),out var retainerId))
                    collectionRetainers.Add(retainerId);
            }
        }
        collectionStoresKnown = true;
    }
    private void ReturnHomeForCollection()
    {
        if (Busy("Lifestream.IsBusy")) return;
        if (trialWorld == null)
        {
            ReadCollectionStores();
            if (!collectSavedSaddle && collectionRetainers.Count == 0)
            {
                Enter(Step.FinishCollection,"保管先に対象品なし。所持品を確認");
                return;
            }
        }
        if (LocalMaterialDelivery)
        {
            if (!BagReady()) return;
            if (collectSavedSaddle) Enter(Step.Saddle,"現在地でチョコボかばんから回収");
            else Enter(Step.Bell,"近くの呼び鈴を確認",360);
            return;
        }
        var home = Plugin.PlayerState.HomeWorld;
        var current = Plugin.PlayerState.CurrentWorld.RowId;
        if (home.RowId == 0 || current == 0) return;
        if (current != home.RowId)
        {
            if (!requested)
            {
                var name = home.Value.Name.ToString();
                ChangeDeliveryWorld(name);
                lsOwned = requested = true;
                Status = $"{donor.Name} — {name}への帰還待ち";
            }
            return;
        }
        if (!BagReady()) return;
        lsOwned = false;
        AuditInventory("回収前のホームワールド確認", home.Value.Name.ToString());
        if (trialWorld == null && collectSavedSaddle) Enter(Step.Saddle,"チョコボかばんから回収");
        else Enter(Step.Bell,"リテイナーを確認",360);
    }
    private Dictionary<uint,int>? saddleBefore, saddleSample;
    private long saddleStableSince;
    private bool verifyingSaddle, sawSaddleClosed;
    private int saddleRetry;

    private Dictionary<uint,int> SaddleCounts()
    {
        var result = new Dictionary<uint,int>();
        foreach (var type in saddle.Where(Loaded))
        {
            var bag = Container(type);
            for (int i = 0; i < bag->Size; i++)
            {
                var slot = bag->GetInventorySlot(i);
                if (slot == null || slot->Quantity <= 0 || !items.Contains(slot->ItemId)) continue;
                var key = Key(slot);
                result[key] = result.GetValueOrDefault(key) + (int)slot->Quantity;
            }
        }
        return result;
    }

    private void CollectSaddle()
    {
        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.InventoryBuddy);
        if (agent == null) return;
        if (!agent->IsAgentActive())
        {
            sawSaddleClosed = true;
            saddleSample = null;
            agent->Show();
            return;
        }
        if (verifyingSaddle && !sawSaddleClosed) return;
        if (SubmarineCycle.ReadyAddon("InventoryBuddy") == null || !BagReady() ||
            !Loaded(saddle[0]) || !Loaded(saddle[1])) return;

        if (saddleBefore == null || verifyingSaddle)
        {
            var current = SaddleCounts();
            var now = Environment.TickCount64;
            if (saddleSample == null || saddleSample.Count != current.Count ||
                current.Any(p => saddleSample.GetValueOrDefault(p.Key) != p.Value))
            {
                saddleSample = current;
                saddleStableSince = now;
                return;
            }
            if (now - saddleStableSince < 2500) return;
            var live = BagCounts(items);
            if (verifyingSaddle)
            {
                var keys = saddleBefore!.Keys.Union(current.Keys).Union(live.Keys).Union(confirmedBags!.Keys).ToArray();
                if (keys.Any(k => live.GetValueOrDefault(k) + current.GetValueOrDefault(k) != saddleBefore.GetValueOrDefault(k)))
                    {
                    Report.Add($"{donor.Name}：かばん再表示後の実数で続行");
                    AuditInventory("かばん再表示後に数量更新");
                    saddleBefore = new(live);
                    foreach (var (key,count) in current) saddleBefore[key] = saddleBefore.GetValueOrDefault(key) + count;
                }
                if (current.Count == 0)
                {
                    VerifyCollectedBags("チョコボかばん再表示後");
                    AuditInventory("チョコボかばん再表示後の照合完了");
                    plugin.ItemInventoryScanner.RefreshDeliveryInventory(false);
                    agent->Hide();
                    Enter(Step.Bell,"リテイナー呼び出しベルへ移動",360);
                    return;
                }
                if (++saddleRetry > 1)
                {
                    confirmedBags = live;
                    Report.Add($"{donor.Name}：再回収後もかばんに残った素材をスキップ");
                    plugin.ItemInventoryScanner.RefreshDeliveryInventory(false);
                    agent->Hide();
                    Enter(Step.Bell,"リテイナー呼び出しベルへ移動",360);
                    return;
                }
                AuditInventory("チョコボかばん再表示後に残数を確認", string.Join(",",current.Select(p=>$"{p.Key}={p.Value}")));
                confirmedBags = live;
                verifyingSaddle = false;
            }
            else
            {
                saddleBefore = new(live);
                foreach (var (key,count) in current) saddleBefore[key] = saddleBefore.GetValueOrDefault(key) + count;
                if (current.Count == 0)
                {
                    plugin.ItemInventoryScanner.RefreshDeliveryInventory(false);
                    agent->Hide();
                    Enter(Step.Bell,"リテイナー呼び出しベルへ移動",360);
                    return;
                }
            }
        }
        if (!Transfer(saddle.Where(Loaded))) return;
        verifyingSaddle = true;
        sawSaddleClosed = false;
        saddleSample = null;
        Status = $"{donor.Name} — かばんを開き直して回収結果を照合";
        agent->Hide();
    }
    private Task<List<Vector3>>? path;
    private bool walking;
    private void StopWalk()
    {
        path = null;
        if (walking) Action("vnavmesh.Path.Stop");
        walking = false;
    }
    private bool Walk(Vector3 goal,float range)
    {
        var position = Plugin.ObjectTable.LocalPlayer!.Position;
        if (Vector3.Distance(position,goal)<=range) { StopWalk(); return true; }
        if (Busy("vnavmesh.Path.IsRunning") || !Busy("vnavmesh.Nav.IsReady")) return false;
        walking = false;
        path ??= Plugin.PluginInterface.GetIpcSubscriber<Vector3,Vector3,bool,float,Task<List<Vector3>>>("vnavmesh.Nav.PathfindWithTolerance").InvokeFunc(position,goal,false,range/2);
        if (!path.IsCompleted) return false;
        var points = path.GetAwaiter().GetResult();
        path = null;
        if (points.Count == 0) throw new InvalidOperationException("移動経路がありません");
        Plugin.PluginInterface.GetIpcSubscriber<List<Vector3>,bool,object>("vnavmesh.Path.MoveTo").InvokeAction(points,false);
        walking = true;
        return false;
    }
    private const uint BellTerritory = 129; // Limsa Lominsa Lower Decks
    private const uint LimsaAetheryte = 8;
    private bool resumeInLimsa;
    private bool bellRouteStarted;
    private bool bellTeleportAccepted;
    private ulong deliveryBell;
    private long bellIdleSince;
    private int bellRetries;
    private void ApproachBell()
    {
        if (trialWorld == null && !ProcurementCollection)
        {
            ReadCollectionStores();
            if (collectionRetainers.Count == 0)
            {
                Enter(Step.FinishCollection,"リテイナーに対象品なし。所持品を確認");
                return;
            }
        }
        if (!ProcurementCollection && Busy("Lifestream.IsBusy")) return;
        lsOwned = false;
        if (resumeInLimsa && Plugin.ClientState.TerritoryType == BellTerritory)
            bellRouteStarted = true;
        if (!LocalMaterialDelivery && !bellRouteStarted)
        {
            var player = Plugin.ObjectTable.LocalPlayer!;
            var atArrival = bellTeleportAccepted && Plugin.ClientState.TerritoryType == BellTerritory &&
                Plugin.ObjectTable.Any(x => x.ObjectKind == ObjectKind.Aetheryte && x.BaseId == LimsaAetheryte &&
                    Vector3.Distance(x.Position, player.Position) <= 20f);
            if (!atArrival || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting])
            {
                bellTeleportAccepted |= TeleportTo(BellTerritory);
                return;
            }
            bellRouteStarted = true;
            Status = $"{donor.Name} — リムサ到着、呼び鈴への経路を探索";
        }
        var label = Plugin.DataManager.GetExcelSheet<EObjName>().GetRow(2000401).Singular.ToString();
        var position = Plugin.ObjectTable.LocalPlayer!.Position;
        var bell = Plugin.ObjectTable.Where(x=>x.IsTargetable && (x.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject) && (x.BaseId==2000401 || x.Name.TextValue==label)).OrderBy(x=>Vector3.DistanceSquared(position,x.Position)).FirstOrDefault();
        if (bell == null)
        {
            Status = LocalMaterialDelivery ? $"{donor.Name} — 現在地の近くに呼び鈴が見つかりません" : $"{donor.Name} — リムサの呼び鈴の読み込み待ち";
            return;
        }
        if (!Walk(bell.Position,3f)) return;
        deliveryBell = bell.GameObjectId;
        bellIdleSince = Environment.TickCount64;
        bellRetries = 0;
        TargetSystem.Instance()->InteractWithObject((NativeObject*)bell.Address,false);
        teleportTerritory=0;
        Enter(Step.Retainers,"リテイナーから回収");
    }
    private void CollectRetainers()
    {
        var list=SubmarineCycle.ReadyAddon("RetainerList");
        var now = Environment.TickCount64;
        var talk = SubmarineCycle.ReadyAddon("Talk");
        if (requested)
        {
            if (list != null && now - bellIdleSince >= 3000)
            {
                list->FireCallbackInt(-1);
                bellIdleSince = now;
            }
            else if (talk != null) plugin.SubmarineCycle.AdvanceRetainerDialogue();
            else if (list == null) Collected();
            return;
        }
        var agent=AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
        if (list == null && talk == null && (agent == null || !agent->IsAgentActive()) &&
            !Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell] &&
            SubmarineCycle.ReadyAddon("SelectString") == null && SubmarineCycle.ReadyAddon("SelectYesno") == null &&
            SubmarineCycle.ReadyAddon("InputNumeric") == null)
        {
            if (now - bellIdleSince < 4000) return;
            if (pendingKey != 0) throw new InvalidOperationException("取り出しの数量確認中に呼び鈴が閉じました");
            var bell = Plugin.ObjectTable.FirstOrDefault(x => x.GameObjectId == deliveryBell && x.IsTargetable &&
                Vector3.Distance(Plugin.ObjectTable.LocalPlayer!.Position,x.Position) <= 3f);
            if (bell == null || bellRetries >= 3) throw new InvalidOperationException("呼び鈴の画面を再表示できません");
            VerifyCollectedBags("呼び鈴の再操作前");
            selected = 0;
            closing = false;
            bellIdleSince = now;
            bellRetries++;
            Status = $"{donor.Name} — 呼び鈴を再操作（{bellRetries}/3）";
            AuditInventory("呼び鈴の再操作", Status);
            TargetSystem.Instance()->InteractWithObject((NativeObject*)bell.Address,false);
            return;
        }
        bellIdleSince = now;
        var manager=RetainerManager.Instance();
        if (manager==null || !manager->IsReady) return;
        if (list!=null)
        {
            if (selected!=0 && !closing) return;
            selected=0;
            closing=false;
            for (uint i=0;trialKey == 0 && i<manager->GetRetainerCount();i++)
            {
                var r=manager->GetRetainerBySortedIndex(i);
                if (r==null || r->RetainerId==0 || visited.Contains(r->RetainerId)) continue;
                if (trialWorld == null && !ProcurementCollection)
                {
                    ReadCollectionStores();
                    if (!collectionRetainers.Contains(r->RetainerId)) continue;
                }
                var flag=11+i*10;
                if (flag>=list->AtkValuesCount || !list->AtkValues[flag].Bool) throw new InvalidOperationException("呼び出せないリテイナーがいます");
                selected=r->RetainerId;
                var args=stackalloc AtkValue[4];
                args[0].SetInt(2); args[1].SetUInt(i); args[2]=default; args[3]=default;
                list->FireCallback(4,args,true);
                return;
            }
            list->FireCallbackInt(-1);
            requested=true;
            return;
        }
        if (agent!=null && agent->IsAgentActive() && !closing)
        {
            var active=manager->GetActiveRetainer();
            if (selected==0 || active==null || active->RetainerId!=selected || !retainers.All(Loaded)) return;
            if (!Transfer(retainers)) return;
            AuditInventory("リテイナー回収直後", active->NameString);
            plugin.ItemInventoryScanner.RefreshDeliveryInventory(true);
            visited.Add(selected);
            closing=true;
            agent->Hide();
            return;
        }
        if (selected!=0 && SubmarineCycle.SelectRetainerOption(closing)) return;
        plugin.SubmarineCycle.AdvanceRetainerDialogue();
    }
    private void StartSlotTrade(Dictionary<uint,int> remaining)
    {
        // Dropbox 1.0.2.15 exposes quantity IPC only for entries initialized by its UI.
        // Use its normal /trade task with our own inventory slots, separate from its UI selection.
        var active = AppDomain.CurrentDomain.GetAssemblies().Where(a =>
            a.GetName().Name == "Dropbox" &&
            Plugin.PluginInterface.GetPlugin(a) is { IsLoaded: true, InternalName: "Dropbox" }).ToArray();
        if (active.Length != 1)
            throw new InvalidOperationException($"使用中のDropboxを特定できません（候補 {active.Length} 件）");
        var assembly = active[0];
        var entry = assembly?.GetType("Dropbox.QueueEntry");
        var ctor = entry?.GetConstructor([typeof(InventoryType), typeof(int), typeof(int)]);
        var enqueue = entry == null ? null : assembly?.GetType("Dropbox.TaskAddItemsToTrade")?.GetMethod(
            "Enqueue", [typeof(IEnumerable<>).MakeGenericType(entry), typeof(int)]);
        if (ctor == null || enqueue == null || entry == null)
            throw new InvalidOperationException("このDropboxではスロット指定トレードを利用できません");

        var offers = new List<object>(5);
        var offered = new Dictionary<uint,int>();
        var counts = new Dictionary<uint,int>();
        foreach (var type in bags)
        {
            var container = Container(type);
            for (int i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot == null || slot->Quantity <= 0 || !remaining.ContainsKey(Key(slot))) continue;
                if (slot->SpiritbondOrCollectability != 0 || slot->GlamourId != 0)
                    throw new InvalidOperationException($"取引できない所持品です（ID {slot->ItemId}）");
                var key = Key(slot);
                var quantity = Math.Min((int)slot->Quantity,remaining[key] - offered.GetValueOrDefault(key));
                if (offers.Count < 5 && quantity > 0)
                {
                    offers.Add(ctor.Invoke([type, i, quantity]));
                    offered[key] = offered.GetValueOrDefault(key) + quantity;
                }
                counts[key] = counts.GetValueOrDefault(key) + (int)slot->Quantity;
            }
        }
        if (offers.Count == 0 || remaining.Any(p => counts.GetValueOrDefault(p.Key) != p.Value + keptOnSender.GetValueOrDefault(p.Key)))
            throw new InvalidOperationException("取引直前に所持数が変わりました");

        dropOwned = true;
        expectedBatchRemainder = new(remaining);
        foreach (var (key,count) in offered) expectedBatchRemainder[key] -= count;
        var slots = Array.CreateInstance(entry, offers.Count);
        Array.Copy(offers.ToArray(), slots, offers.Count);
        AuditInventory("トレード申込", string.Join(", ", offered.Select(p => $"{p.Key}={p.Value}")));
        enqueue.Invoke(null, [slots, 0]);
    }
}
