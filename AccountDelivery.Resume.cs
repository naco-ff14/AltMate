using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AltMate;

internal sealed unsafe partial class AccountDelivery
{
    private sealed record ResumeData(ulong Origin, ulong Account, ulong Recipient, Sender Current,
        Sender[] Remaining, uint[] Items, ulong[] Verified, Step Phase,
        Dictionary<uint,int> Manifest, Dictionary<uint,int> Baseline, Dictionary<uint,int>? Targets = null, Dictionary<uint,int>? Budget = null, Dictionary<uint,int>? Kept = null);
    private static string ResumePath(ulong id) => Path.Combine(Folder,$"delivery-paused-{id}.json");
    private string? activeResumeFile;
    private void SaveResume()
    {
        activeResumeFile = ResumePath(donor.Id);
        WriteAtomic(activeResumeFile,new ResumeData(deliveryOrigin,senderAccount,recipient,donor,
            donors.ToArray(),items.ToArray(),lobbyVerifiedDonors.ToArray(),step,manifest,baseline,deliveryTargets,deliveryBudget,keptOnSender));
        activeResumeFile = null;
    }
    private void ClearResumeFile()
    {
        if (activeResumeFile != null) File.Delete(activeResumeFile);
        activeResumeFile = null;
    }
    private ulong lastResumeCharacter;
    private long nextResumeRead;
    private ResumeData? paused;
    internal string? ResumeLabel()
    {
        var me = Plugin.PlayerState.ContentId;
        if (me == 0) return null;
        if (me != lastResumeCharacter || Environment.TickCount64 >= nextResumeRead)
        {
            lastResumeCharacter = me;
            nextResumeRead = Environment.TickCount64 + 1500;
            paused = Read<ResumeData>(ResumePath(me));
        }
        return paused?.Current.Id == me ? $"{paused.Current.Name}から再開（残り{1+paused.Remaining.Length}人）" : null;
    }
    internal void Resume()
    {
        if (Running || discoveryActive) return;
        try
        {
            var me = Plugin.PlayerState.ContentId;
            var data = Read<ResumeData>(ResumePath(me));
            if (data == null || data.Current.Id != me || me == data.Recipient || LiveAccount()==0)
                throw new InvalidOperationException("停止した送り元でログインしてください");
            if (!Receivers().Any(p=>p.ContentId == data.Recipient))
                throw new InvalidOperationException("前回の受取キャラBでログインし、AltMateを読み込んでください");
            if (data.Phase is Step.Travel or Step.Prepare)
            {
                if (!BagReady()) throw new InvalidOperationException("再開前に所持品の読み込みを待ってください");

            }
            if (Busy("Dropbox.IsBusy") || Busy("Lifestream.IsBusy"))
                throw new InvalidOperationException("移動・トレードの終了を待って再開してください");
            accountLease = Lease($"automation-account-{data.Account}.lock");
            recipientLease = Lease($"trade-recipient-{data.Recipient}.lock");
            deliveryOrigin = data.Origin;
            senderAccount = data.Account;
            recipient = data.Recipient;
            items = data.Items.ToHashSet();
            lobbyVerifiedDonors.Clear();
            lobbyVerifiedDonors.UnionWith(data.Verified);
            donors.Clear();
            donors.Enqueue(data.Current);
            foreach (var c in data.Remaining) donors.Enqueue(c);
            deliveryTargets = data.Targets;
            deliveryBudget = data.Budget;
            BeginDonor();
            activeResumeFile = ResumePath(me);
            resumeInLimsa = Plugin.ClientState.TerritoryType == BellTerritory &&
                Plugin.PlayerState.CurrentWorld.RowId == Plugin.PlayerState.HomeWorld.RowId;
            if ((LocalMaterialDelivery || resumeInLimsa) && data.Phase == Step.Retainers &&
                Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell])
            {
                var manager = FFXIVClientStructs.FFXIV.Client.Game.RetainerManager.Instance();
                var active = manager == null ? null : manager->GetActiveRetainer();
                selected = active == null ? 0 : active->RetainerId;
                var pos = Plugin.ObjectTable.LocalPlayer!.Position;
                deliveryBell = Plugin.ObjectTable.Where(x => x.BaseId == 2000401 && x.IsTargetable)
                    .OrderBy(x => System.Numerics.Vector3.DistanceSquared(pos,x.Position)).FirstOrDefault()?.GameObjectId ?? 0;
                bellRetries = 0;
                bellIdleSince = Environment.TickCount64;
                Enter(Step.Retainers,"開いている呼び鈴から回収を再開");
            }
            else if ((LocalMaterialDelivery || resumeInLimsa) && data.Phase is Step.Bell or Step.Retainers)
                Enter(Step.Bell,"現在地から呼び鈴へ",360);
            if (data.Phase == Step.Trading)
            {
                manifest = data.Manifest;
                baseline = data.Baseline;
                keptOnSender = data.Kept ?? new();
                nonce = Guid.NewGuid().ToString("N");
                WriteAtomic(RequestPath(recipient),new ReceiptRequest(nonce,me,Plugin.ObjectTable.LocalPlayer!.GameObjectId,recipient,items.ToArray(),DateTime.UtcNow));
                Enter(Step.Trading,"停止前の取引結果を照合",600);
            }
            else if (data.Phase is Step.Travel or Step.Prepare)
            {
                manifest = data.Manifest;
                confirmedBags = new(manifest);
                Enter(Step.Travel,"回収済みの所持品でBへの移動を再開",360);
            }
        }
        catch (Exception ex) { Stop(ex.Message); }
    }
}
