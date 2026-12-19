using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;

namespace AltMate;

internal sealed unsafe partial class AccountDelivery
{
    private string? auditWorld;
    private uint teleportTerritory;
    private long teleportStarted, nextTeleport;

    private void ChangeDeliveryWorld(string destination)
    {
        VerifyCollectedBags("ワールド移動直前");
        AuditInventory("ワールド移動前", destination);
        if (!Plugin.PluginInterface.GetIpcSubscriber<string,bool>("Lifestream.ChangeWorld").InvokeFunc(destination))
            throw new InvalidOperationException($"{destination} へのワールド移動を開始できません");
        auditWorld = destination;
    }

    private void AuditInventory(string action, string? detail = null)
    {
        try
        {
            var loggedIn = Plugin.ClientState.IsLoggedIn && Plugin.PlayerState.IsLoaded;
            var readable = loggedIn && Plugin.PlayerState.ContentId == donor.Id &&
                !Plugin.Condition.Any(ConditionFlag.BetweenAreas,ConditionFlag.BetweenAreas51) && BagReady();
            var counts = readable ? BagCounts(items) : null;
            var sheet = Plugin.DataManager.GetExcelSheet<Item>();
            var record = new
            {
                time = DateTimeOffset.Now, action, detail, sender = donor.Name, recipient,
                phase = step.ToString(), world = loggedIn ? Plugin.PlayerState.CurrentWorld.Value.Name.ToString() : null,
                territory = Plugin.ClientState.TerritoryType, readable,
                items = items.Order().Select(id => new {
                    id, name = sheet.GetRow(id).Name.ToString(),
                    nq = counts == null ? (int?)null : counts.TryGetValue(id,out var n) ? n : 0,
                    hq = counts == null ? (int?)null : counts.TryGetValue(id+Hq,out var h) ? h : 0
                }).ToArray()
            };
            var directory = Path.Combine(Folder,"delivery-logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory,$"delivery-{DateTime.Now:yyyyMMdd}-{Environment.ProcessId}.jsonl");
            File.AppendAllText(path,JsonConvert.SerializeObject(record)+Environment.NewLine);
        }
        catch (Exception ex) { Plugin.Log.Warning(ex,"Delivery inventory log write failed"); }
    }
}
