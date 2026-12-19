using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace AltMate;

public sealed partial class MainWindow
{
    private readonly HashSet<ulong> companyWorkers = new();
    private WorkerOrder[]? workOrders;
    private int workOrderPlan;
    private long workOrderRevision;
    private readonly Dictionary<(ulong,uint),int> workerInventory = new();

    private void BuildWorkOrders()
    {
        var previous = workOrders ?? [];
        var workers = OrderedCharacters().Where(c => companyWorkers.Contains(c.ContentId))
            .OrderBy(c => c.ContentId).Select(c => new WorkerOrder(c.ContentId,
                c.CharacterName + "@" + c.WorldName, [], new()) { DeliveryOutputs = new(), AssignmentId = Guid.NewGuid() }).ToArray();
        if (workers.Length == 0) return;

        // Reserve stock for workshop submissions before spending any on ingredient recipes.
        var stock = new Dictionary<uint,int>();
        int SpendStock(uint item, int need)
        {
            if (!stock.TryGetValue(item, out var have))
                have = plugin.ItemInventory.Search(item.ToString()).Where(x => x.ItemId == item).Sum(x => x.Quantity);
            var used = Math.Min(need, have);
            stock[item] = have - used;
            return need - used;
        }
        var roots = companyMaterialsCache.Where(m => NormalRecipes.ContainsKey(m.ItemId))
            .Select(m => (Id: m.ItemId, Missing: SpendStock(m.ItemId, m.Required)))
            .Where(r => r.Missing > 0).OrderByDescending(r => r.Missing).ThenBy(r => r.Id).ToArray();
        var spare = new Dictionary<(ulong,uint),int>();
        void Make(WorkerOrder worker, uint item, int need)
        {
            var recipe = NormalRecipes[item];
            var yield = (int)recipe.AmountResult;
            var count = checked((need + yield - 1) / yield);
            var output = checked(count * yield);
            var index = worker.Jobs.FindIndex(j => j.Item == item);
            var old = index >= 0 ? worker.Jobs[index] : new CraftJob(item, 0, 0);
            var job = new CraftJob(item, checked(old.Crafts + count), checked(old.Output + output));
            if (index >= 0) worker.Jobs[index] = job;
            else worker.Jobs.Add(job);
            spare[(worker.Id,item)] = checked(spare.GetValueOrDefault((worker.Id,item)) + output - need);
            for (var i = 0; i < recipe.Ingredient.Count; i++)
            {
                var child = recipe.Ingredient[i].RowId;
                var qty = checked(count * (int)recipe.AmountIngredient[i]);
                if (child == 0 || qty == 0) continue;
                SubmarineFramePlan.Add(worker.Ingredients, child, qty);
                if (!NormalRecipes.ContainsKey(child)) continue;
                var key = (worker.Id,child);
                var use = Math.Min(spare.GetValueOrDefault(key), qty);
                spare[key] = spare.GetValueOrDefault(key) - use;
                var missing = SpendStock(child, qty - use);
                if (missing > 0) Make(worker, child, missing);
            }
        }
        foreach (var root in roots)
        {
            var owners = previous.Where(w => w.DeliveryOutputs?.ContainsKey(root.Id) ??
                w.Jobs.Any(j => j.Item == root.Id)).Select(w => w.Id).Distinct().ToArray();
            var worker = owners.Length == 1 ? workers.FirstOrDefault(w => w.Id == owners[0]) : null;
            worker ??= workers.OrderBy(w => w.Jobs.Sum(j => j.Crafts)).ThenBy(w => w.Id).First();
            worker.DeliveryOutputs![root.Id] = root.Missing;
            var key = (worker.Id,root.Id);
            var use = Math.Min(spare.GetValueOrDefault(key), root.Missing);
            spare[key] = spare.GetValueOrDefault(key) - use;
            if (root.Missing > use) Make(worker, root.Id, root.Missing - use);
        }
        var depths = new Dictionary<uint,int>();
        int Depth(uint id)
        {
            if (depths.TryGetValue(id, out var depth)) return depth;
            if (NormalRecipes.TryGetValue(id, out var recipe))
                depth = 1 + recipe.Ingredient.Where(x => x.RowId != 0)
                    .Select(x => Depth(x.RowId)).DefaultIfEmpty().Max();
            return depths[id] = depth;
        }
        foreach (var worker in workers)
            worker.Jobs.Sort((a,b) => Depth(a.Item).CompareTo(Depth(b.Item)));
        workOrders = workers;
        workOrderPlan = companyMaterialsCacheSignature;
        workOrderRevision = -1;
        SaveCraftPlans();
    }

    internal void RecordCraftResult(uint item, int quantity)
    {
        var owner = Plugin.PlayerState.ContentId;
        if (owner == 0) return;
        RefreshCraftPlansFromConfiguration();
        var worker = workOrders?.FirstOrDefault(w => w.Id == owner);
        var job = worker?.Jobs.FirstOrDefault(j => j.Item == item);
        if (worker == null || job == null || job.Crafts <= 0 || job.Output <= 0) return;
        var done = worker.Progress.GetValueOrDefault(item)?.Crafts ?? 0;
        if (done >= job.Crafts) return;
        var perCraft = Math.Max(1, job.Output / job.Crafts);
        var successes = Math.Max(1, quantity / perCraft);
        worker.Progress[item] = new((int)Math.Min(job.Crafts, (long)done + successes), DateTime.UtcNow);
        SaveCraftPlans();
    }

    private bool pendingCraftsOnly;
    private ulong fcTradeRecipient;
    private ulong fcCollectionRecipient;

    private void DrawCompanyWorkOrders()
    {
        if (ImGui.TreeNode("全体で不足している一次素材"))
        {
            var missing = companyRawMaterialsCache.Where(m => m.Missing > 0).ToArray();
            if (missing.Length == 0) ImGui.TextUnformatted("不足なし");
            foreach (var material in missing)
                DrawCopyableItemName($"{material.Name} ×{material.Missing:N0}", $"missing-{material.ItemId}", material.Name);
            ImGui.TreePop();
        }
        ImGui.Separator();
        ImGui.TextColored(ThemeAccent, "製作担当と素材の受け渡し");
        if (ImGui.BeginCombo("製作担当",companyWorkers.Count==0 ? "担当キャラを選択" : $"{companyWorkers.Count} 人を選択中"))
        {
            foreach (var c in OrderedCharacters())
            {
                var enabled = companyWorkers.Contains(c.ContentId);
                if (ImGui.Checkbox($"{c.CharacterName}@{c.WorldName}##worker{c.ContentId}",ref enabled))
                {
                    if (enabled) companyWorkers.Add(c.ContentId); else companyWorkers.Remove(c.ContentId);
                    if (workOrders != null)
                        workOrders = workOrders.Where(w => companyWorkers.Contains(w.Id)).ToArray();
                    workOrderRevision = -1;
                    SaveCraftPlans();
                }
            }
            ImGui.EndCombo();
        }
        if (workOrderPlan != companyMaterialsCacheSignature) workOrders=null;
        ImGui.TextWrapped("納品物ごとに担当を決め、中間素材もその担当が必要な分を製作します。");
        ImGui.BeginDisabled(companyWorkers.Count==0 || plugin.AccountDelivery.Running);
        if (ImGui.Button(workOrders == null ? "納品物ごとに割り振る" : "納品物ごとに担当表を再計算")) BuildWorkOrders();
        ImGui.EndDisabled();
        if (workOrders==null) return;
        if (workOrderRevision!=plugin.ItemInventory.Revision)
        {
            workerInventory.Clear();
            foreach(var id in workOrders.SelectMany(w=>w.Ingredients.Keys).Distinct())
            {
                var stock=plugin.ItemInventory.Search(id.ToString());
                foreach(var w in workOrders)
                    workerInventory[(w.Id,id)]=stock.Where(x=>x.ItemId==id && x.StorageKind==ItemStorageKind.Inventory &&
                        x.OwnerKey==$"character:{w.Id}").Sum(x=>x.Quantity);
            }
            workOrderRevision=plugin.ItemInventory.Revision;
        }
        var sheet=Plugin.DataManager.GetExcelSheet<Item>();
        var service = plugin.AccountDelivery;
        if (service.Running)
        {
            ImGui.TextWrapped(service.Status);
            if (ImGui.Button("実行中の受け渡しを停止")) service.Stop();
        }
        if (!ImGui.BeginTabBar("##fc-work-actions")) return;
        if (ImGui.BeginTabItem("今の所持品から担当に渡す"))
        {
            DrawWorkerTransfer(false);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("別キャラを巡回して回収"))
        {
            DrawWorkerTransfer(true);
            ImGui.EndTabItem();
        }
        if (!ImGui.BeginTabItem("担当別の製作・素材表"))
        {
            ImGui.EndTabBar();
            return;
        }
        var currentId = Plugin.PlayerState.ContentId;
        var current = workOrders.FirstOrDefault(w => w.Id == currentId);
        ImGui.Checkbox("未完了のみ", ref pendingCraftsOnly);
        ImGui.TextDisabled("各担当の所持品とクリスタルで、上から順に製作した場合の見込みです。");
        if (current != null)
        {
            ImGui.TextColored(ThemeAccent, $"自分の製作　{current.Name}");
            DrawWorkerReadiness(current, sheet);
        }
        foreach (var worker in workOrders.Where(w => w.Id != currentId))
        {
            if (!ImGui.CollapsingHeader($"{worker.Name} の製作##craft-{worker.Id}",
                current == null ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None)) continue;
            DrawWorkerReadiness(worker, sheet);
        }
        ImGui.TextColored(ThemeAccent, "担当別に渡す素材");
        foreach(var w in workOrders)
        {
            if (!ImGui.TreeNode($"{w.Name}##order{w.Id}")) continue;
            var selfMade = w.IntermediateOutputs();
            var needed = RemainingIngredients(w);
            if (needed.Count == 0) ImGui.TextDisabled("残りの製作に必要な素材はありません。");
            if (needed.Count>0 && ImGui.BeginTable("配布材料",5,ImGuiTableFlags.RowBg|ImGuiTableFlags.BordersInnerH))
            {
                foreach(var title in new[]{"残りの製作に使う素材","残り必要数","本人所持","担当内で製作","あと渡す"}) ImGui.TableSetupColumn(title);
                ImGui.TableHeadersRow();
                foreach(var (id,qty) in needed)
                {
                    var held = w.Id == currentId ? ReadLocalMaterials(w)?.GetValueOrDefault(id) : workerInventory.GetValueOrDefault((w.Id,id));
                    ImGui.TableNextRow(); ImGui.TableNextColumn(); DrawCopyableItemName(sheet.GetRow(id).Name.ToString(), $"ingredient-{w.Id}-{id}");
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(qty.ToString("N0"));
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(held?.ToString("N0") ?? "読込中");
                    var made = Math.Min(qty,selfMade.GetValueOrDefault(id));
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(made.ToString("N0"));
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(held.HasValue ? Math.Max(0,qty-held.Value-made).ToString("N0") : "—");
                }
                ImGui.EndTable();
            }
            ImGui.TreePop();
        }
        ImGui.EndTabItem();
        ImGui.EndTabBar();
    }

    private Dictionary<uint,int> RemainingIngredients(WorkerOrder worker)
    {
        var needed = new Dictionary<uint,int>(worker.Ingredients);
        foreach (var job in worker.Jobs)
        {
            var done = Math.Clamp(worker.Progress.GetValueOrDefault(job.Item)?.Crafts ?? 0, 0, job.Crafts);
            if (done == 0 || !NormalRecipes.TryGetValue(job.Item, out var recipe)) continue;
            for (var i = 0; i < recipe.Ingredient.Count; i++)
            {
                var id = recipe.Ingredient[i].RowId;
                if (!needed.TryGetValue(id, out var qty)) continue;
                var left = qty - (long)done * recipe.AmountIngredient[i];
                if (left <= 0) needed.Remove(id);
                else needed[id] = (int)left;
            }
        }
        return needed;
    }

    private WorkerOrder? liveMaterialWorker;
    private long nextMaterialRead;
    private Dictionary<uint,int>? liveMaterials;

    private Dictionary<uint,int>? ReadLocalMaterials(WorkerOrder worker)
    {
        var now = Environment.TickCount64;
        if (worker != liveMaterialWorker || now >= nextMaterialRead)
        {
            liveMaterialWorker = worker;
            nextMaterialRead = now + 500;
            liveMaterials = AccountDelivery.CurrentMaterialCounts(worker.Ingredients.Keys.ToHashSet());
        }
        return liveMaterials;
    }

    private void DrawWorkerReadiness(WorkerOrder worker, Lumina.Excel.ExcelSheet<Item> sheet)
    {
        var local = worker.Id == Plugin.PlayerState.ContentId;
        var live = local ? ReadLocalMaterials(worker) : null;
        if (local && live == null)
        {
            ImGui.TextDisabled("所持品の読み込み待ち");
            return;
        }
        var available = live != null ? new Dictionary<uint,int>(live) :
            worker.Ingredients.Keys.ToDictionary(id => id, id => workerInventory.GetValueOrDefault((worker.Id, id)));
        var rows = new List<(CraftJob Job, int Left, int CanMake, string Missing)>();
        foreach (var job in worker.Jobs)
        {
            var left = job.Crafts - Math.Clamp(worker.Progress.GetValueOrDefault(job.Item)?.Crafts ?? 0, 0, job.Crafts);
            var canMake = 0;
            var missing = "";
            if (left > 0 && NormalRecipes.TryGetValue(job.Item, out var recipe))
            {
                var costs = new Dictionary<uint,int>();
                for (var i = 0; i < recipe.Ingredient.Count; i++)
                    if (recipe.Ingredient[i].RowId != 0 && recipe.AmountIngredient[i] > 0)
                        SubmarineFramePlan.Add(costs, recipe.Ingredient[i].RowId, (int)recipe.AmountIngredient[i]);
                canMake = costs.Aggregate(left, (count, p) => Math.Min(count, available.GetValueOrDefault(p.Key) / p.Value));
                if (canMake < left)
                    missing = string.Join("、", costs.Where(p => (long)left * p.Value > available.GetValueOrDefault(p.Key))
                        .Select(p => $"{sheet.GetRow(p.Key).Name} ×{(long)left * p.Value - available.GetValueOrDefault(p.Key):N0}"));
                foreach (var (item, cost) in costs)
                    available[item] = available.GetValueOrDefault(item) - canMake * cost;
                available[job.Item] = checked(available.GetValueOrDefault(job.Item) + canMake * (job.Output / job.Crafts));
            }
            else if (left > 0) missing = "レシピ未取得";
            rows.Add((job, left, canMake, missing));
        }
        var unfinished = rows.Count(r => r.Left > 0);
        var shortRows = rows.Count(r => r.CanMake < r.Left);
        ImGui.TextUnformatted(unfinished == 0 ? "未完了の製作なし" : shortRows == 0
            ? $"残り {unfinished} 品目すべて製作可能" : $"残り {unfinished} 品目のうち {shortRows} 品目で素材不足");
        if (!ImGui.BeginTable($"##craft-readiness-{worker.Id}", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH)) return;
        foreach (var title in new[] { "作るもの", "素材の充足", "あと何個", "残り回数", "予定個数", "完了回数" })
            ImGui.TableSetupColumn(title);
        ImGui.TableHeadersRow();
        foreach (var (job, left, possible, missing) in rows)
        {
            if (pendingCraftsOnly && left == 0) continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); DrawCopyableItemName(sheet.GetRow(job.Item).Name.ToString(), $"job-{worker.Id}-{job.Item}");
            ImGui.TableNextColumn();
            if (left == 0) ImGui.TextDisabled("完了");
            else if (possible == left) ImGui.TextColored(new System.Numerics.Vector4(.48f,.88f,.68f,1), "全数可");
            else
            {
                ImGui.TextColored(new System.Numerics.Vector4(1,.73f,.4f,1), $"{possible:N0} / {left:N0} 回可");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(missing);
            }
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{(long)left * job.Output / Math.Max(1,job.Crafts):N0} 個");
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{left:N0} 回");
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{job.Output:N0} 個");
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{job.Crafts-left:N0} 回");
        }
        ImGui.EndTable();
    }

    private void DrawWorkerTransfer(bool collect)
    {
        var orders = workOrders!;
        var service = plugin.AccountDelivery;
        var sender = orders.FirstOrDefault(w => w.Id == Plugin.PlayerState.ContentId);
        ImGui.TextWrapped(collect
            ? "製作担当以外のキャラから、所持品・チョコボかばん・リテイナーの素材を集めます。送り元が複数いるとログアウトして次のキャラに切り替わります。"
            : $"送り手：{Plugin.PlayerState.CharacterName}（操作中）　所持品から相手の不足分を渡します。");
        if (!collect && sender != null) ImGui.TextDisabled("自分の担当製作に必要な素材は手元に残します。");
        ref var selected = ref (collect ? ref fcCollectionRecipient : ref fcTradeRecipient);
        var recipientId = selected;
        var recipient = orders.FirstOrDefault(w => w.Id == recipientId && w.Id != Plugin.PlayerState.ContentId);
        if (ImGui.BeginCombo("受け取る担当", recipient?.Name ?? "相手を選択"))
        {
            foreach (var w in orders.Where(w => w.Id != Plugin.PlayerState.ContentId))
                if (ImGui.Selectable(w.Name, selected == w.Id)) { selected = w.Id; recipient = w; }
            ImGui.EndCombo();
        }
        if (recipient == null) return;
        var sheet = Plugin.DataManager.GetExcelSheet<Item>();
        var outputs = recipient.IntermediateOutputs();
        var targets = RemainingIngredients(recipient).Where(p => !sheet.GetRow(p.Key).IsUntradable)
            .ToDictionary(p => p.Key, p => p.Value - outputs.GetValueOrDefault(p.Key))
            .Where(p => p.Value > (collect ? workerInventory.GetValueOrDefault((recipient.Id,p.Key)) : 0)).ToDictionary();
        var ready = service.Receivers().Any(peer => peer.ContentId == recipient.Id);
        if (!ready) ImGui.TextWrapped("受け取る担当を別アカウントでログインさせ、受取側でも最新版のAltMateを読み込んでください。");
        else if (targets.Count == 0) ImGui.TextDisabled("渡す対象素材がありません。");
        ImGui.BeginDisabled(!ready || targets.Count == 0 || service.Running || service.DiscoveryActive);
        if (RunButton(collect ? $"キャラ切替を伴う回収を開始 → {recipient.Name}" : $"所持品から不足分を渡す → {recipient.Name}"))
        {
            if (collect) service.Preview(recipient.Id, targets.Keys);
            service.Start(recipient.Id, targets.Keys, targets, collect ? companyWorkers : null, collect ? null : sender == null ? new Dictionary<uint,int>() : RemainingIngredients(sender));
        }
        ImGui.EndDisabled();
        if (!service.Running) ImGui.TextWrapped(service.Status);
    }
}
