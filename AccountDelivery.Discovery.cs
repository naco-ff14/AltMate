using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace AltMate;

internal sealed unsafe partial class AccountDelivery
{
    private Sender[] preview = [];
    internal IEnumerable<string> PreviewNames => preview.Select(c => c.Name);
    internal bool DiscoveryActive => discoveryActive;
    private bool discoveryActive, ownsDiscoveryTravel;
    private long nextDiscoveryTick, discoveryDeadline, stableSince;
    private enum DiscoveryStep { AwaitTitle, ReadWorld, LeaveWorld, ReturnLogin }
    private DiscoveryStep discoveryStep;
    private readonly Queue<(string Name,string World)> worlds = new();
    private string originName = "", originWorld = "", stableList = "";
    private ulong originId, originAccount;
    private int originSlot;
    private (string Name,string World) probe;
    private FileStream? discoveryLease;

    private Sender[] PlannedSenders(ulong to, IEnumerable<uint> ids)
    {
        var id = Plugin.PlayerState.ContentId;
        var account = LiveAccount();
        if (id == 0 || account == 0) return [];
        var selected = ids.ToHashSet();
        if (selected.Count == 0) return [];
        // Only the current player has readable live bags. Partial loads can prove
        // presence, but cannot prove absence in a page that hasn't loaded yet.
        bool found = false, complete = true;
        foreach (var type in bags)
        {
            if (type == FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Crystals &&
                !selected.Any(i=>i is >= 2 and <= 19)) continue;
            if (FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance() == null || !Loaded(type))
            {
                complete = false;
                continue;
            }
            var container = Container(type);
            for (int i=0; i<container->Size && !found; i++)
            {
                var slot = container->GetInventorySlot(i);
                found = slot != null && slot->Quantity > 0 && selected.Contains(slot->ItemId);
            }
        }
        var stock = selected.SelectMany(SavedStock).Where(r=>r.Quantity > 0).ToArray();
        return DeliveryRoster(id,to,account).Where(c=>c.Id != to &&
            ((c.Id == id && found) || stock.Any(row=>BelongsTo(row,c) &&
                (c.Id != id || row.StorageKind != ItemStorageKind.Inventory || !complete))))
            .OrderByDescending(c=>c.Id==id).ThenBy(c=>c.Name).ToArray();
    }
    internal void Preview(ulong to, IEnumerable<uint> ids)
    {
        try { Directory.CreateDirectory(Folder); preview = PlannedSenders(to,ids); }
        catch (Exception ex) { preview = []; Status = ex.Message; }
    }
    internal void Discover(IEnumerable<uint> ids)
    {
        if (Running || discoveryActive) return;
        try
        {
            originId = Plugin.PlayerState.ContentId;
            originAccount = LiveAccount();
            if (originId == 0 || originAccount == 0) throw new InvalidOperationException("送り元でログインしてください");
            originName = Plugin.PlayerState.CharacterName;
            originWorld = Plugin.PlayerState.HomeWorld.Value.Name.ToString();
            if (Plugin.PlayerState.CurrentWorld.RowId != Plugin.PlayerState.HomeWorld.RowId)
                throw new InvalidOperationException("名簿更新は送り元のホームワールドで開始してください");
            worlds.Clear();
            var probes = ids.SelectMany(SavedStock).Where(r=>r.Quantity > 0 && !string.IsNullOrWhiteSpace(r.WorldName))
                .Select(r=>(Name:r.OwnerName.Split(" / ")[0],World:r.WorldName)).Where(r=>r.Name.Length > 0)
                .DistinctBy(r=>r.World);
            worlds.Enqueue((originName,originWorld));
            foreach (var world in probes.Where(w=>w.World!=originWorld)) worlds.Enqueue(world);
            if (Busy("Lifestream.IsBusy") || AutoRetainerState("GetMultiModeStatus"))
                throw new InvalidOperationException("LifestreamとAutoRetainerマルチモードを待機状態にしてください");
            Directory.CreateDirectory(Folder);
            discoveryLease = Lease($"automation-account-{originAccount}.lock");
            originSlot = -1;
            preview = [];
            lobbyCharacters.Clear();
            discoveryActive = true;
            var logout = Plugin.PluginInterface.GetIpcSubscriber<int>("Lifestream.Logout");
            if (!logout.HasFunction) throw new InvalidOperationException("Lifestreamのログアウト機能が必要です");
            logout.InvokeFunc();
            ownsDiscoveryTravel = true;
            DiscoveryPhase(DiscoveryStep.AwaitTitle,"名簿確認のためタイトルへ移動中");
        }
        catch(Exception ex) { FinishDiscovery(ex.Message); }
    }
    private void DiscoveryPhase(DiscoveryStep phase,string message)
    {
        discoveryStep = phase;
        Status = message;
        discoveryDeadline = Environment.TickCount64 + 150000;
        stableList = "";
        stableSince = 0;
    }
    private void AbortDiscoveryTravel()
    {
        if (ownsDiscoveryTravel && Busy("Lifestream.IsBusy")) Action("Lifestream.Abort");
        ownsDiscoveryTravel = false;
    }
    internal void FinishDiscovery(string reason)
    {
        discoveryActive = false;
        try { AbortDiscoveryTravel(); }
        finally
        {
            lobbyCharacters.Clear();
            discoveryLease?.Dispose();
            discoveryLease = null;
            Status = reason;
        }
    }
    private void TickDiscovery(long now)
    {
        if (now > discoveryDeadline) { FinishDiscovery(Status + "：時間切れ"); return; }
        if (discoveryStep == DiscoveryStep.ReturnLogin)
        {
            if (!Plugin.ClientState.IsLoggedIn || LiveAccount()==0) return;
            FinishDiscovery(Plugin.PlayerState.ContentId==originId
                ? "名簿を更新しました" : "開始時と異なるキャラでログインしました");
            return;
        }
        if (Plugin.ClientState.IsLoggedIn) return;
        if (discoveryStep == DiscoveryStep.AwaitTitle)
        {
            if (Busy("Lifestream.IsBusy") || !Busy("Lifestream.CanAutoLogin")) return;
            if (!worlds.TryDequeue(out probe))
            {
                if (!Plugin.PluginInterface.GetIpcSubscriber<string,string,bool>("Lifestream.ConnectAndLogin").InvokeFunc(originName,originWorld))
                    throw new InvalidOperationException("送り元への再ログインに失敗しました");
                ownsDiscoveryTravel = true;
                DiscoveryPhase(DiscoveryStep.ReturnLogin,"送り元に再ログイン中");
                return;
            }
            if (!Plugin.PluginInterface.GetIpcSubscriber<string,string,bool>("Lifestream.ConnectAndOpenCharaSelect").InvokeFunc(probe.Name,probe.World))
                throw new InvalidOperationException("キャラクター選択画面を開けません");
            ownsDiscoveryTravel = true;
            DiscoveryPhase(DiscoveryStep.ReadWorld,probe.World + " の所属キャラを確認中");
            return;
        }
        var menu = SubmarineCycle.ReadyAddon("_CharaSelectListMenu");
        if (discoveryStep == DiscoveryStep.LeaveWorld)
        {
            if (Busy("Lifestream.CanAutoLogin")) { DiscoveryPhase(DiscoveryStep.AwaitTitle,"次のワールドを確認中"); return; }
            var confirm = SubmarineCycle.ReadyAddon("SelectYesno");
            if (confirm != null)
            {
                var prompt = confirm->GetTextNodeById(2);
                if (prompt != null && prompt->NodeText.ToString().Trim() is "タイトル画面に戻りますか？" or "タイトル画面に戻りますか?" or "Return to the title screen?")
                    confirm->FireCallbackInt(0);
            }
            else if (SubmarineCycle.ReadyAddon("SelectOk") == null)
            {
                var back = SubmarineCycle.ReadyAddon("_CharaSelectReturn");
                var agent = AgentLobby.Instance();
                if (back == null || agent == null || agent->TemporaryLocked) return;
                var button = back->GetComponentButtonById(4);
                if (button == null || !button->IsEnabled || button->AtkComponentBase.OwnerNode == null) return;
                var click = button->AtkComponentBase.OwnerNode->AtkResNode.AtkEventManager.Event;
                if (click == null) return;
                back->ReceiveEvent(click->State.EventType, (int)click->Param, click);
                nextDiscoveryTick = now + 2000;
            }
            return;
        }
        var lobby = AgentLobby.Instance();
        if (menu == null || lobby == null || lobby->TemporaryLocked || lobby->WorldId == 0 ||
            !Plugin.DataManager.GetExcelSheet<World>().TryGetRow(lobby->WorldId,out var world) || world.Name.ToString()!=probe.World) return;
        // Stop the owned world-search task before it cycles past a world with no matching character.
        AbortDiscoveryTravel();
        lobbyCharacters.Clear();
        CaptureLobbyCharacters();
        if (originSlot < 0)
        {
            if (!lobbyCharacters.ContainsKey(originId) || lobby->ServiceAccountIndex < 0) return;
            originSlot = lobby->ServiceAccountIndex;
        }
        if (originSlot != lobby->ServiceAccountIndex)
            throw new InvalidOperationException("別のサービスアカウントが選択されたため名簿更新を停止しました");
        string signature = string.Join(",",lobbyCharacters.Keys.Order());
        if (stableSince == 0 || signature!=stableList) { stableSince=now; stableList=signature; return; }
        if (now-stableSince < 2500) return;
        // Bind the confirmed service-slot listing to the character that started discovery.
        var verified = lobbyCharacters.Select(p => new Sender(p.Key,$"{p.Value.Name}@{p.Value.World}")).ToArray();
        WriteAtomic(Path.Combine(Folder,$"delivery-roster-{originId}-{lobby->WorldId}.json"),verified);
        foreach (var (cid,row) in lobbyCharacters)
        {
            var prior = Read<Membership>(MembershipPath(cid));
            if (prior != null && prior.AccountId != originAccount) continue;
            WriteAtomic(MembershipPath(cid),new Membership(cid,originAccount,row.Name,row.World));
        }
        DiscoveryPhase(DiscoveryStep.LeaveWorld,probe.World+" の確認完了。タイトルに戻ります");
    }
}
