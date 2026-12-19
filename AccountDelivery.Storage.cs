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
            throw new InvalidOperationException(stage + "で回収済み所持数が変わりました。移動と取引を停止します");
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
            if (now > pendingUntil)
                throw new InvalidOperationException($"取り出しを確認できません（元スロット残り{remaining}・所持{counts.GetValueOrDefault(pendingKey)}/{expected}）");
            if (remaining != expectedSlotRemaining || SourceCount(sources,pendingKey) != expectedSourceTotal ||
                counts.GetValueOrDefault(pendingKey) != expected)
            {
                matchingSince = 0;
                return false;
            }
            if (matchingSince == 0) matchingSince = now;
            if (now-matchingSince < 1500) return false;
            AuditInventory("取り出し両側照合", $"{pendingSource}[{pendingSlot}] key={pendingKey} 移動数={pendingQuantity} 元残数={remaining}");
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
    private void CollectSaddle()
    {
        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.InventoryBuddy);
        if (agent == null) return;
        if (!agent->IsAgentActive()) { agent->Show(); return; }
        if (!Loaded(saddle[0]) || !Loaded(saddle[1]) || !Transfer(saddle.Where(Loaded))) return;
        plugin.ItemInventoryScanner.RefreshDeliveryInventory(false);
        agent->Hide();
        Enter(Step.Bell,"リテイナー呼び出しベルへ移動",360);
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
    private void ApproachBell()
    {
        if (Busy("Lifestream.IsBusy") || AutoRetainerState("IsBusy")) return;
        lsOwned = false;
        if (Plugin.PlayerState.CurrentWorld.RowId != Plugin.PlayerState.HomeWorld.RowId)
        {
            if (!requested) { ChangeDeliveryWorld(Plugin.PlayerState.HomeWorld.Value.Name.ToString()); requested=true; lsOwned=true; }
            return;
        }
        var label = Plugin.DataManager.GetExcelSheet<EObjName>().GetRow(2000401).Singular.ToString();
        var position = Plugin.ObjectTable.LocalPlayer!.Position;
        var bell = Plugin.ObjectTable.Where(x=>x.IsTargetable && (x.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject) && (x.BaseId==2000401 || x.Name.TextValue==label)).OrderBy(x=>Vector3.DistanceSquared(position,x.Position)).FirstOrDefault();
        if (bell == null)
        {
            if (Plugin.ClientState.TerritoryType != 129) TeleportTo(129);
            return;
        }
        if (!Walk(bell.Position,3f)) return;
        if (AutoRetainerLoaded && !Busy("AutoRetainer.GetSuppressed"))
        {
            Plugin.PluginInterface.GetIpcSubscriber<bool,object>("AutoRetainer.SetSuppressed").InvokeAction(true);
            suppressedByUs=true;
        }
        TargetSystem.Instance()->InteractWithObject((NativeObject*)bell.Address,false);
        teleportTerritory=0;
        Enter(Step.Retainers,"リテイナーから回収");
    }
    private void CollectRetainers()
    {
        var list=SubmarineCycle.ReadyAddon("RetainerList");
        if (requested) { if (list==null && SubmarineCycle.ReadyAddon("Talk")==null) Collected(); else plugin.SubmarineCycle.AdvanceRetainerDialogue(); return; }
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
                if (trialWorld == null && !plugin.ItemInventory.MayHoldDeliveryItems(r->RetainerId,items)) continue;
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
        var agent=AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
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
    private IEnumerator<Item>? queueScan;
    private bool CheckEmptyQueue()
    {
        queueScan ??= Plugin.DataManager.GetExcelSheet<Item>().AsEnumerable().GetEnumerator();
        var get = Plugin.PluginInterface.GetIpcSubscriber<uint,bool,int>("Dropbox.GetItemQuantity");
        for (var i=0;i<512;i++)
        {
            if (!queueScan.MoveNext())
            {
                queueScan.Dispose();
                queueScan = null;
                return true;
            }
            var row = queueScan.Current;
            if (row.RowId != 0 && (get.InvokeFunc(row.RowId,false)>0 || (row.CanBeHq && get.InvokeFunc(row.RowId,true)>0)))
                throw new InvalidOperationException("Dropboxの既存キューを空にしてください");
        }
        return false;
    }
}
