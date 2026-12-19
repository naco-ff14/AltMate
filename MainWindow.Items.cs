using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AltMate;

public sealed partial class MainWindow
{
    private string itemSearch = string.Empty;
    private IReadOnlyList<StoredItemRecord> itemSearchResults = Array.Empty<StoredItemRecord>();
    private string lastItemSearch = "\0";
    private string recipeSearch = string.Empty;
    private string lastRecipeSearch = "\0";
    private int recipeCraftCount = 1;
    private uint selectedStorageRecipeId;
    private readonly List<RecipePlanEntry> recipeCraftPlan = new();
    private RecipeMaterial[] recipeMaterialsCache = Array.Empty<RecipeMaterial>();
    private RecipeMaterial[] recipeRawMaterialsCache = Array.Empty<RecipeMaterial>();
    private long recipeMaterialsCacheRevision = -1;
    private int recipeMaterialsCacheSignature;
    private IReadOnlyList<(uint Id, string Name)> storageRecipeCandidates = Array.Empty<(uint, string)>();
    private DateTime nextItemResultRefreshUtc;
    private long observedItemInventoryRevision = -1;
    private bool recipeMissingOnly;
    private bool recipeRawMissingOnly;
    private string companyRecipeSearch = string.Empty;
    private string lastCompanyRecipeSearch = "\0";
    private uint selectedCompanyRecipeId;
    private bool companyMissingOnly;
    private bool companyRawMissingOnly;
    private uint selectedCompanyBreakdownItemId;
    private readonly List<CompanyCraftPlanEntry> companyCraftPlan = new();
    private CompanyMaterial[] companyMaterialsCache = Array.Empty<CompanyMaterial>();
    private CompanyMaterial[] companyRawMaterialsCache = Array.Empty<CompanyMaterial>();
    private long companyMaterialsCacheRevision = -1;
    private int companyMaterialsCacheSignature;
    private Dictionary<uint, Recipe>? normalRecipeByResultItem;
    private IReadOnlyList<(uint Id, string Name)> companyRecipeCandidates = Array.Empty<(uint, string)>();
    private DateTime observedCraftPlansUpdatedAtUtc;

    private bool openPlanDelivery;
    private string planDeliveryMessage = "";

    private void RefreshPlannerInventory()
    {
        var inventoryRevision = plugin.ItemInventory.Revision;
        if (inventoryRevision != observedItemInventoryRevision)
        {
            observedItemInventoryRevision = inventoryRevision;
            nextItemResultRefreshUtc = default;
        }
    }

    private void DrawCompanyPlan()
    {
        RefreshCraftPlansFromConfiguration();
        RefreshPlannerInventory();
        DrawCompanyCraftStoragePlanner();
    }

    private void DrawItemWorkspace()
    {
        RefreshCraftPlansFromConfiguration();
        RefreshPlannerInventory();
        if (!ImGui.BeginTabBar("##item-pages")) return;
        FeatureTab(Loc.L("受け渡し", "Trade"), DrawAccountDelivery, openPlanDelivery ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
        openPlanDelivery = false;
        FeatureTab(Loc.L("在庫検索", "Inventory"), DrawItems);
        FeatureTab(Loc.L("製作素材", "Recipe materials"), DrawRecipeStoragePlanner);
        FeatureTab(Loc.L("FC製作", "Company crafting"), DrawCompanyCraftStoragePlanner);
        ImGui.EndTabBar();
    }

    private void DrawItems()
    {
        ImGui.TextColored(ThemeAccent, Loc.L("全キャラ アイテム管理", "All-character item storage"));
        ImGui.TextDisabled(Loc.L(
            "各保管先をゲームで読み込んだ時点の情報を保存します。FCチェストはFC単位で1回だけ集計します。",
            "Stores the latest data loaded by the game. FC chests are counted once per free company."));
        if (ImGui.Button(Loc.L("全アイテム一覧を別ウィンドウで開く", "Open all items in a separate window")))
            plugin.ItemCatalogWindow.Open();
        ImGui.Spacing();

        ImGui.Separator();
        ImGui.TextColored(new Vector4(0.47f, 0.65f, 0.78f, 1f),
            Loc.L("アイテムを直接検索", "Direct item search"));

        ImGui.SetNextItemWidth(MathF.Min(480 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##item-storage-search",
            Loc.L("アイテム名またはアイテムIDで検索", "Search by item name or item ID"), ref itemSearch, 120);
        if (!string.Equals(itemSearch, lastItemSearch, StringComparison.Ordinal) ||
            DateTime.UtcNow >= nextItemResultRefreshUtc)
        {
            lastItemSearch = itemSearch;
            nextItemResultRefreshUtc = DateTime.UtcNow.AddSeconds(2);
            itemSearchResults = itemSearch.Trim().Length < 1
                ? Array.Empty<StoredItemRecord>()
                : plugin.ItemInventory.Search(itemSearch);
        }

        ImGui.SameLine();
        ImGui.TextDisabled(Loc.L($"{itemSearchResults.Select(x => x.ItemId).Distinct().Count():N0}件",
            $"{itemSearchResults.Select(x => x.ItemId).Distinct().Count():N0} items"));
        ImGui.Separator();

        if (string.IsNullOrWhiteSpace(itemSearch))
        {
            ImGui.Spacing();
            ImGui.TextWrapped(Loc.L(
                "作りたいアイテムの素材名を入力すると、どのキャラクターのどの保管先に何個あるか表示します。",
                "Enter a material name to see which character and storage location holds it."));
            DrawItemScanGuide();
            return;
        }
        if (itemSearchResults.Count == 0)
        {
            ImGui.TextDisabled(Loc.L("保存済みデータに該当するアイテムがありません。", "No matching item in saved data."));
            DrawItemScanGuide();
            return;
        }

        foreach (var itemGroup in itemSearchResults.GroupBy(x => x.ItemId))
        {
            var first = itemGroup.First();
            var total = itemGroup.Sum(x => x.Quantity);
            var itemOpen = ImGui.CollapsingHeader($"{first.ItemName}  ×{total:N0}##stored-item-{first.ItemId}",
                ImGuiTreeNodeFlags.DefaultOpen);
            CopyItemNameOnClick(first.ItemName);
            if (!itemOpen)
                continue;

            if (!ImGui.BeginTable($"item-locations-{first.ItemId}", 4,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
                continue;
            ImGui.TableSetupColumn(Loc.L("キャラクター／FC", "Character / FC"), ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn(Loc.L("保管先", "Storage"), ImGuiTableColumnFlags.WidthStretch, 1.5f);
            ImGui.TableSetupColumn(Loc.L("個数", "Qty"), ImGuiTableColumnFlags.WidthFixed, 72 * ImGuiHelpers.GlobalScale);
            ImGui.TableSetupColumn(Loc.L("最終確認", "Last seen"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableHeadersRow();
            foreach (var row in itemGroup.OrderBy(x => x.StorageKind).ThenBy(x => x.OwnerName))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(string.IsNullOrWhiteSpace(row.WorldName)
                    ? row.OwnerName : $"{row.OwnerName} @ {row.WorldName}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.StorageName);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{row.Quantity:N0}{(row.IsHq ? " HQ" : string.Empty)}");
                ImGui.TableNextColumn();
                var local = row.ScannedAtUtc.ToLocalTime();
                var stale = DateTime.UtcNow - row.ScannedAtUtc > TimeSpan.FromDays(7);
                if (stale) ImGui.TextColored(new Vector4(0.96f, 0.68f, 0.25f, 1f), local.ToString("M/d HH:mm"));
                else ImGui.TextUnformatted(local.ToString("M/d HH:mm"));
            }
            ImGui.EndTable();
            ImGui.Spacing();
        }
    }

    private void RestoreCraftPlans()
    {
        var saved = plugin.Configuration.CraftPlans ?? new CraftPlanSettings();
        recipeCraftPlan.Clear();
        recipeCraftPlan.AddRange((saved.Recipes ?? new List<SavedRecipePlanEntry>())
            .Where(x => x.RecipeId != 0)
            .Select(x => new RecipePlanEntry(x.RecipeId, Math.Clamp(x.CraftCount, 1, 9999))));
        companyCraftPlan.Clear();
        companyCraftPlan.AddRange((saved.CompanyCrafts ?? new List<SavedCompanyCraftPlanEntry>())
            .Where(x => x.SequenceId != 0)
            .Select(x => new CompanyCraftPlanEntry(x.SequenceId, Math.Clamp(x.Quantity, 1, 9999))));
        reusableParts.Clear();
        foreach (var (id,count) in saved.ReusableParts ?? new())
            if (count > 0) reusableParts[id] = Math.Min(count,9999);
        companyWorkers.Clear();
        companyWorkers.UnionWith(saved.CompanyWorkers ?? new());
        workOrders = saved.WorkOrders?.Where(w => w != null && companyWorkers.Contains(w.Id) &&
            w.Jobs != null && w.Ingredients != null).ToArray();
        workOrderPlan = PlanSignature(companyCraftPlan.Select(x => (x.SequenceId,x.Quantity)));
        workOrderRevision = -1;
        observedCraftPlansUpdatedAtUtc = saved.UpdatedAtUtc;
        recipeMaterialsCacheRevision = -1;
        companyMaterialsCacheRevision = -1;
    }

    private void RefreshCraftPlansFromConfiguration()
    {
        var saved = plugin.Configuration.CraftPlans;
        if (saved is not null && saved.UpdatedAtUtc > observedCraftPlansUpdatedAtUtc)
            RestoreCraftPlans();
    }

    private void SaveCraftPlans()
    {
        var saved = new CraftPlanSettings
        {
            Recipes = recipeCraftPlan.Select(x => new SavedRecipePlanEntry
            {
                RecipeId = x.RecipeId,
                CraftCount = x.CraftCount,
            }).ToList(),
            CompanyCrafts = companyCraftPlan.Select(x => new SavedCompanyCraftPlanEntry
            {
                SequenceId = x.SequenceId,
                Quantity = x.Quantity,
            }).ToList(),
            ReusableParts = reusableParts.Where(p => p.Value > 0).ToDictionary(),
            CompanyWorkers = new(companyWorkers),
            WorkOrders = workOrders != null && workOrderPlan == PlanSignature(companyCraftPlan.Select(x => (x.SequenceId,x.Quantity)))
                ? workOrders : null,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        saved.DetailsUpdatedAtUtc = saved.UpdatedAtUtc;
        plugin.Configuration.CraftPlans = saved;
        observedCraftPlansUpdatedAtUtc = saved.UpdatedAtUtc;
        plugin.Configuration.Save();
    }

    private void DrawRecipeStoragePlanner()
    {
        ImGui.TextColored(new Vector4(0.47f, 0.65f, 0.78f, 1f),
            Loc.L("作りたいアイテムから素材を探す", "Find materials for a recipe"));
        ImGui.SetNextItemWidth(MathF.Min(420 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X - 130 * ImGuiHelpers.GlobalScale));
        ImGui.InputTextWithHint("##stored-recipe-search", Loc.L("製作アイテム名", "Crafted item name"),
            ref recipeSearch, 120);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110 * ImGuiHelpers.GlobalScale);
        ImGui.InputInt(Loc.L("回##stored-craft-count", "crafts##stored-craft-count"), ref recipeCraftCount, 1, 10);
        recipeCraftCount = Math.Clamp(recipeCraftCount, 1, 9999);

        if (!string.Equals(recipeSearch, lastRecipeSearch, StringComparison.Ordinal))
        {
            lastRecipeSearch = recipeSearch;
            selectedStorageRecipeId = 0;
            var term = recipeSearch.Trim();
            storageRecipeCandidates = term.Length < 1
                ? Array.Empty<(uint, string)>()
                : Plugin.DataManager.GetExcelSheet<Recipe>()
                    .Where(x => x.ItemResult.RowId != 0 &&
                                x.ItemResult.Value.Name.ToString().Contains(term, StringComparison.CurrentCultureIgnoreCase))
                    .Select(x => (x.RowId, x.ItemResult.Value.Name.ToString()))
                    .OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase)
                    .Take(20).ToArray();
            if (storageRecipeCandidates.Count == 1)
                selectedStorageRecipeId = storageRecipeCandidates[0].Id;
        }

        if (storageRecipeCandidates.Count > 0 && selectedStorageRecipeId == 0)
        {
            ImGui.SetNextItemWidth(MathF.Min(540 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
            var preview = Loc.L("レシピを選択", "Select a recipe");
            if (ImGui.BeginCombo("##stored-recipe-candidate", preview))
            {
                foreach (var candidate in storageRecipeCandidates)
                    if (ImGui.Selectable($"{candidate.Name}  (Recipe #{candidate.Id})##stored-recipe-{candidate.Id}"))
                        selectedStorageRecipeId = candidate.Id;
                ImGui.EndCombo();
            }
        }

        if (selectedStorageRecipeId != 0 &&
            Plugin.DataManager.GetExcelSheet<Recipe>().TryGetRow(selectedStorageRecipeId, out var selectedRecipe))
        {
            var selectedName = selectedRecipe.ItemResult.Value.Name.ToString();
            if (ImGui.Button(Loc.L($"「{selectedName}」を制作リストに追加",
                    $"Add {selectedName} to craft list")))
            {
                var existing = recipeCraftPlan.FindIndex(x => x.RecipeId == selectedStorageRecipeId);
                if (existing >= 0) recipeCraftPlan[existing].CraftCount = checked(
                    recipeCraftPlan[existing].CraftCount + recipeCraftCount);
                else recipeCraftPlan.Add(new RecipePlanEntry(selectedStorageRecipeId, recipeCraftCount));
                SaveCraftPlans();
                selectedStorageRecipeId = 0;
                recipeSearch = string.Empty;
                lastRecipeSearch = "\0";
                recipeCraftCount = 1;
            }
        }

        if (recipeCraftPlan.Count == 0)
        {
            ImGui.TextDisabled(Loc.L("制作するアイテムを検索してリストに追加してください。",
                "Search for crafted items and add them to the list."));
            return;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted(Loc.L("制作リスト", "Craft list"));
        var removeAt = -1;
        for (var planIndex = 0; planIndex < recipeCraftPlan.Count; planIndex++)
        {
            var entry = recipeCraftPlan[planIndex];
            if (!Plugin.DataManager.GetExcelSheet<Recipe>().TryGetRow(entry.RecipeId, out var recipeRow)) continue;
            var resultName = recipeRow.ItemResult.Value.Name.ToString();
            ImGui.PushID($"recipe-plan-{entry.RecipeId}");
            DrawCopyableItemText(resultName);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(95 * ImGuiHelpers.GlobalScale);
            var crafts = entry.CraftCount;
            if (ImGui.InputInt(Loc.L("回", "crafts"), ref crafts, 1, 10))
            {
                entry.CraftCount = Math.Clamp(crafts, 1, 9999);
                SaveCraftPlans();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.L("削除", "Remove"))) removeAt = planIndex;
            ImGui.PopID();
        }
        if (removeAt >= 0)
        {
            recipeCraftPlan.RemoveAt(removeAt);
            SaveCraftPlans();
        }
        if (recipeCraftPlan.Count > 0 &&
            ImGui.SmallButton(Loc.L("すべて消去##recipe-plan-clear", "Clear all##recipe-plan-clear")))
        {
            recipeCraftPlan.Clear();
            SaveCraftPlans();
        }

        var planSignature = PlanSignature(recipeCraftPlan.Select(x => (x.RecipeId, x.CraftCount)));
        if (recipeMaterialsCacheRevision != observedItemInventoryRevision || recipeMaterialsCacheSignature != planSignature)
        {
            var requiredItems = new Dictionary<uint, int>();
            foreach (var entry in recipeCraftPlan)
            {
                if (!Plugin.DataManager.GetExcelSheet<Recipe>().TryGetRow(entry.RecipeId, out var recipe)) continue;
                for (var ingredientIndex = 0; ingredientIndex < recipe.Ingredient.Count; ingredientIndex++)
                {
                    var ingredient = recipe.Ingredient[ingredientIndex];
                    var amount = recipe.AmountIngredient[ingredientIndex];
                    if (ingredient.RowId == 0 || amount == 0) continue;
                    var required = checked((int)amount * entry.CraftCount);
                    requiredItems.TryGetValue(ingredient.RowId, out var current);
                    requiredItems[ingredient.RowId] = checked(current + required);
                }
            }
            recipeMaterialsCache = requiredItems.Select(pair =>
            {
                var item = Plugin.DataManager.GetExcelSheet<Item>().GetRow(pair.Key);
                var locations = plugin.ItemInventory.Search(pair.Key.ToString());
                var owned = locations.Sum(row => row.Quantity);
                return new RecipeMaterial(pair.Key, item.Name.ToString(), IsCrystalMaterial(item), pair.Value, owned,
                    Math.Max(0, pair.Value - owned), locations);
            }).OrderByDescending(x => x.Missing > 0)
              .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

            var rawRequired = new Dictionary<uint, int>();
            foreach (var material in recipeMaterialsCache.Where(x => !x.IsCrystal))
            {
                var quantityToExpand = HasNormalRecipe(material.ItemId)
                    ? material.Missing
                    : material.Required;
                if (quantityToExpand > 0)
                    ExpandToRawMaterials(material.ItemId, quantityToExpand, rawRequired, new HashSet<uint>());
            }
            recipeRawMaterialsCache = rawRequired.Select(pair =>
            {
                var item = Plugin.DataManager.GetExcelSheet<Item>().GetRow(pair.Key);
                var locations = plugin.ItemInventory.Search(pair.Key.ToString());
                var owned = locations.Sum(row => row.Quantity);
                return new RecipeMaterial(pair.Key, item.Name.ToString(), IsCrystalMaterial(item), pair.Value, owned,
                    Math.Max(0, pair.Value - owned), locations);
            }).OrderByDescending(x => x.Missing > 0)
              .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            recipeMaterialsCacheRevision = observedItemInventoryRevision;
            recipeMaterialsCacheSignature = planSignature;
        }
        var materials = recipeMaterialsCache;
        var rawMaterials = recipeRawMaterialsCache;
        var missingTypes = materials.Count(x => !x.IsCrystal && x.Missing > 0);
        ImGui.TextColored(missingTypes == 0
                ? new Vector4(0.35f, 0.9f, 0.5f, 1f)
                : new Vector4(0.96f, 0.68f, 0.25f, 1f),
            missingTypes == 0
                ? Loc.L("必要素材はすべて揃っています。", "All required materials are available.")
                : Loc.L($"{missingTypes:N0}種類の素材が不足しています。", $"{missingTypes:N0} material types are missing."));
        ImGui.SameLine();
        ImGui.Checkbox(Loc.L("不足のみ", "Missing only"), ref recipeMissingOnly);
        DrawRecipeMaterialTable("stored-recipe-materials", materials.Where(x => !x.IsCrystal).ToArray(), recipeMissingOnly);

        ImGui.Spacing();
        if (!ImGui.CollapsingHeader(Loc.L("一次素材まで分解", "Expanded to raw materials"),
                ImGuiTreeNodeFlags.DefaultOpen)) return;
        ImGui.TextDisabled(Loc.L(
            "中間素材の不足分を通常レシピで分解し、必要な一次素材を合算します。クリスタル類は表示しません。",
            "Expands missing intermediates and totals the required raw materials. Crystals are hidden."));
        ImGui.SameLine();
        ImGui.Checkbox(Loc.L("不足のみ##recipe-raw-missing", "Missing only##recipe-raw-missing"),
            ref recipeRawMissingOnly);
        DrawRecipeMaterialTable("stored-recipe-raw-materials",
            rawMaterials.Where(x => !x.IsCrystal).ToArray(), recipeRawMissingOnly);
    }

    private void DrawRecipeMaterialTable(string id, IReadOnlyList<RecipeMaterial> materials, bool missingOnly)
    {
        if (!ImGui.BeginTable(id, 4,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(Loc.L("素材", "Material"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn(Loc.L("必要／所持", "Need / owned"), ImGuiTableColumnFlags.WidthFixed, 105 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("不足", "Missing"), ImGuiTableColumnFlags.WidthFixed, 70 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("保管場所", "Locations"), ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableHeadersRow();
        foreach (var material in materials)
        {
            if (missingOnly && material.Missing == 0) continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawCopyableItemName(material.Name, $"recipe-material-{material.ItemId}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{material.Required:N0} / {material.Owned:N0}");
            ImGui.TableNextColumn();
            if (material.Missing > 0) ImGui.TextColored(new Vector4(0.96f, 0.42f, 0.38f, 1f), material.Missing.ToString("N0"));
            else ImGui.TextColored(new Vector4(0.35f, 0.9f, 0.5f, 1f), "0");
            ImGui.TableNextColumn();
            if (material.Locations.Count == 0) ImGui.TextDisabled("—");
            else ItemLocationDisplay.Draw(material.Locations);
        }
        ImGui.EndTable();
    }

    private static void DrawItemScanGuide()
    {
        ImGui.Spacing();
        ImGui.TextColored(new Vector4(0.47f, 0.65f, 0.78f, 1f), Loc.L("更新方法", "How data updates"));
        ImGui.BulletText(Loc.L("所持品・チョコボかばん・アーマリーチェスト：ログイン中に自動更新", "Inventory / saddlebag / armoury chest: automatic while logged in"));
        ImGui.BulletText(Loc.L("リテイナー：各リテイナーを開くと更新", "Retainers: open each retainer"));
        ImGui.BulletText(Loc.L("FCチェスト：チェストを開き、各タブを読み込むと更新", "FC chest: open the chest and load its tabs"));
        ImGui.BulletText(Loc.L("愛蔵品・ミラージュドレッサー：宿屋などで画面を開くと更新", "Armoire / glamour dresser: open them at an inn or similar location"));
    }

    private void DrawCompanyCraftStoragePlanner()
    {
        if (!ImGui.BeginTabBar("##fc-planner")) return;
        if (ImGui.BeginTabItem(Loc.L("製作計画", "Plan")))
        {
            DrawCompanyPlanEditor();
            ImGui.EndTabItem();
        }
        if (companyCraftPlan.Count > 0)
        {
            RefreshCompanyMaterialCache();
            if (ImGui.BeginTabItem(Loc.L("素材・保管場所", "Materials and storage")))
            {
                ImGui.TextWrapped(Loc.L("必要数と全キャラの在庫を比較できます。「保管場所」に所持者と個数が表示されます。",
                    "Compare requirements with stock across characters. Locations show each owner and quantity."));
                if (ImGui.CollapsingHeader(Loc.L("工房に納品するアイテム", "Workshop submissions")))
                    DrawCompanyMaterialTable("company-direct", directCompanyMaterials, false);
                DrawCompanyProcurement();
                DrawCompanyRawMaterials();
                DrawCompanyRecipeLinks(companyMaterialsCache);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(Loc.L("製作担当・配布", "Assignments and distribution")))
            {
                DrawCompanyWorkOrders();
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem(Loc.L("一括受け渡し", "Bulk transfer")))
            {
                DrawCompanyDeliveryPreparation();
                ImGui.EndTabItem();
            }
        }
        ImGui.EndTabBar();
    }

    private void DrawCompanyPlanEditor()
    {
        ImGui.Separator();
        ImGui.TextColored(new Vector4(0.47f, 0.65f, 0.78f, 1f),
            Loc.L("作りたいパーツ・外装を追加", "Find materials for a company craft"));
        ImGui.SetNextItemWidth(MathF.Min(420 * ImGuiHelpers.GlobalScale,
            ImGui.GetContentRegionAvail().X - 130 * ImGuiHelpers.GlobalScale));
        ImGui.InputTextWithHint("##company-recipe-search",
            Loc.L("飛空艇・潜水艦パーツ、ハウス外装など", "Airship/submersible parts, house exteriors, etc."),
            ref companyRecipeSearch, 120);
        if (!string.Equals(companyRecipeSearch, lastCompanyRecipeSearch, StringComparison.Ordinal))
        {
            lastCompanyRecipeSearch = companyRecipeSearch;
            selectedCompanyRecipeId = 0;
            var term = companyRecipeSearch.Trim();
            companyRecipeCandidates = term.Length < 1
                ? Array.Empty<(uint, string)>()
                : Plugin.DataManager.GetExcelSheet<CompanyCraftSequence>()
                    .Where(x => x.ResultItem.RowId != 0 &&
                                x.ResultItem.Value.Name.ToString().Contains(term,
                                    StringComparison.CurrentCultureIgnoreCase))
                    .Select(x => (x.RowId, x.ResultItem.Value.Name.ToString()))
                    .OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase)
                    .Take(30).ToArray();
            if (companyRecipeCandidates.Count == 1)
                selectedCompanyRecipeId = companyRecipeCandidates[0].Id;
        }

        if (companyRecipeCandidates.Count > 0 && selectedCompanyRecipeId == 0)
        {
            ImGui.SetNextItemWidth(MathF.Min(540 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X));
            if (ImGui.BeginCombo("##company-recipe-candidate", Loc.L("FC制作レシピを選択", "Select a company craft")))
            {
                foreach (var candidate in companyRecipeCandidates)
                    if (ImGui.Selectable($"{candidate.Name}  (#{candidate.Id})##company-recipe-{candidate.Id}"))
                        selectedCompanyRecipeId = candidate.Id;
                ImGui.EndCombo();
            }
        }

        if (selectedCompanyRecipeId != 0 &&
            Plugin.DataManager.GetExcelSheet<CompanyCraftSequence>().TryGetRow(selectedCompanyRecipeId, out var selected))
        {
            if (ImGui.Button(Loc.L($"「{selected.ResultItem.Value.Name}」を計画に追加",
                    $"Add {selected.ResultItem.Value.Name} to plan")))
            {
                var existing = companyCraftPlan.FindIndex(x => x.SequenceId == selectedCompanyRecipeId);
                if (existing >= 0) companyCraftPlan[existing].Quantity++;
                else companyCraftPlan.Add(new CompanyCraftPlanEntry(selectedCompanyRecipeId, 1));
                SaveCraftPlans();
                selectedCompanyRecipeId = 0;
                companyRecipeSearch = string.Empty;
                lastCompanyRecipeSearch = "\0";
            }
        }

        if (companyCraftPlan.Count == 0)
        {
            ImGui.TextDisabled(Loc.L("製作するパーツや外装を検索して計画に追加してください。",
                "Search for parts or exteriors and add them to the plan."));
            return;
        }

        ImGui.Spacing();
        ImGui.TextUnformatted(Loc.L("製作するものと数量", "Craft plan"));
        var removeAt = -1;
        for (var index = 0; index < companyCraftPlan.Count; index++)
        {
            var entry = companyCraftPlan[index];
            if (!Plugin.DataManager.GetExcelSheet<CompanyCraftSequence>().TryGetRow(entry.SequenceId, out var row))
                continue;
            ImGui.PushID($"company-plan-{entry.SequenceId}");
            DrawCopyableItemText(row.ResultItem.Value.Name.ToString());
            ImGui.SameLine();
            ImGui.SetNextItemWidth(95 * ImGuiHelpers.GlobalScale);
            var quantity = entry.Quantity;
            if (ImGui.InputInt(Loc.L("個", "items"), ref quantity, 1, 10))
            {
                entry.Quantity = Math.Clamp(quantity, 1, 9999);
                SaveCraftPlans();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.L("削除", "Remove"))) removeAt = index;
            ImGui.PopID();
        }
        if (removeAt >= 0)
        {
            companyCraftPlan.RemoveAt(removeAt);
            SaveCraftPlans();
        }
        ImGui.SameLine();
        if (companyCraftPlan.Count > 0 &&
            ImGui.SmallButton(Loc.L("すべて消去##company-plan-clear", "Clear all##company-plan-clear")))
        {
            companyCraftPlan.Clear();
            SaveCraftPlans();
        }

        if (companyCraftPlan.Count == 0) return;
        RefreshCompanyMaterialCache();
        if (frameRows.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextColored(ThemeAccent, "フレーム交換（素材屋）");
            ImGui.TextWrapped("流用数には、交換してよい手持ちの通常品だけを入力してください。計画で完成品として残す通常品は別に製作します。");
            foreach (var (frame, part, exchange, craft) in frameRows)
            {
                ImGui.PushID((int)frame.ItemId);
                ImGui.TextUnformatted($"{frame.Name}　必要 {frame.Required} ／ 所持 {frame.Owned} ／ 交換 {exchange}");
                if (part == 0) ImGui.TextWrapped("交換元が未解決です。調達合計に交換元の素材を含めていません。");
                else
                {
                    ImGui.TextUnformatted($"{Plugin.DataManager.GetExcelSheet<Item>().GetRow(part).Name}　新規製作 {craft}");
                    var reuse = reusableParts.GetValueOrDefault(frame.ItemId);
                    ImGui.SetNextItemWidth(110 * ImGuiHelpers.GlobalScale);
                    if (ImGui.InputInt("交換に使える通常品", ref reuse))
                    {
                        reusableParts[frame.ItemId] = Math.Clamp(reuse, 0, 9999);
                        workOrders = null;
                        SaveCraftPlans();
                        companyMaterialsCacheRevision = -1;
                    }
                }
                ImGui.PopID();
            }
        }
        ImGui.TextWrapped(Loc.L("必要素材と所持者は「素材・保管場所」、分担して作る品目は「製作担当・配布」で確認できます。",
            "Open Materials and storage to find stock, or Assignments and distribution to divide the work."));
    }

    private void RefreshCompanyMaterialCache()
    {
        var companyPlanSignature = PlanSignature(companyCraftPlan.Select(x => (x.SequenceId, x.Quantity)));
        if (companyMaterialsCacheRevision != observedItemInventoryRevision ||
            companyMaterialsCacheSignature != companyPlanSignature)
        {
            var direct = new Dictionary<uint,int>();
            var frames = new HashSet<uint>();
            var sequences = Plugin.DataManager.GetExcelSheet<CompanyCraftSequence>();
            var japanese = Plugin.DataManager.GetExcelSheet<Item>(Dalamud.Game.ClientLanguage.Japanese);
            foreach (var planEntry in companyCraftPlan)
            {
                if (!sequences.TryGetRow(planEntry.SequenceId, out var sequence)) continue;
                var supplies = new Dictionary<uint,int>();
                AddCompanySupplies(sequence, planEntry.Quantity, supplies);
                var modified = japanese.GetRow(sequence.ResultItem.RowId).Name.ToString().Contains("改級艦");
                foreach (var (id, count) in supplies)
                {
                    SubmarineFramePlan.Add(direct, id, count);
                    if (SubmarineFramePlan.Sources.ContainsKey(id) ||
                        (modified && japanese.GetRow(id).Name.ToString().EndsWith("フレーム")))
                        frames.Add(id);
                }
            }
            directCompanyMaterials = CompanyRows(direct);
            var procurement = direct.Where(p => !frames.Contains(p.Key)).ToDictionary();
            frameRows.Clear();
            foreach (var frame in directCompanyMaterials.Where(m => frames.Contains(m.ItemId)))
            {
                var resolved = SubmarineFramePlan.Sources.TryGetValue(frame.ItemId, out var source) &&
                    sequences.TryGetRow(source.Sequence, out var normal) && normal.ResultItem.RowId == source.Item;
                var (exchange, craft) = SubmarineFramePlan.Quantities(frame.Required, frame.Owned, reusableParts.GetValueOrDefault(frame.ItemId));
                frameRows.Add((frame, resolved ? source.Item : 0, exchange, craft));
                if (resolved && craft > 0) AddCompanySupplies(sequences.GetRow(source.Sequence), craft, procurement);
            }
            companyMaterialsCache = CompanyRows(procurement);
            var rawRequired = ExpandProcurement(companyMaterialsCache, out companyMaterialDemand);
            companyRawMaterialsCache = rawRequired.Select(pair =>
            {
                var item = Plugin.DataManager.GetExcelSheet<Item>().GetRow(pair.Key);
                var locations = plugin.ItemInventory.Search(pair.Key.ToString());
                var owned = locations.Sum(x => x.Quantity);
                return new CompanyMaterial(pair.Key, item.Name.ToString(), ClassifyCompanyMaterial(item),
                    IsCrystalMaterial(item), pair.Value, owned,
                    Math.Max(0, pair.Value - owned), locations);
            }).OrderByDescending(x => x.Missing > 0)
              .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            companyMaterialsCacheRevision = observedItemInventoryRevision;
            companyMaterialsCacheSignature = companyPlanSignature;
        }
    }

    private void DrawCompanyDeliveryPreparation()
    {
        var materials = companyMaterialsCache;
        var rawMaterials = companyRawMaterialsCache;
        ImGui.TextColored(ThemeAccent, Loc.L("受け渡しリストを作る", "Material delivery"));
        ImGui.TextWrapped(Loc.L("次の画面で受取キャラを選び、回収を開始します。ここで選んだ区分が受け渡しリストを置き換えます。実行時は対象品を所持数すべて回収します。",
            "Replace the trade list with the chosen materials. Senders deliver their full stacks."));
        ImGui.BeginDisabled(plugin.AccountDelivery.Running || plugin.AccountDelivery.DiscoveryActive);
        if (RunButton(Loc.L("納品素材＋一次素材をまとめて受け渡しへ", "Prepare all supply and raw materials")))
            PreparePlanDelivery(materials.UnionBy(rawMaterials, m => m.ItemId));
        if (ImGui.Button(Loc.L("納品素材を受け渡しへ", "Prepare supply delivery")))
            PreparePlanDelivery(materials);
        if (rawMaterials.Length > 0 && ImGui.Button(Loc.L("一次素材を受け渡しへ", "Prepare raw material delivery")))
            PreparePlanDelivery(rawMaterials);
        ImGui.EndDisabled();
        if (planDeliveryMessage.Length > 0) ImGui.TextWrapped(planDeliveryMessage);
    }

    private void DrawCompanyProcurement()
    {
        var materials = companyMaterialsCache;
        var missingTypes = materials.Count(x => !x.IsCrystal && x.Missing > 0);
        ImGui.TextColored(missingTypes == 0
                ? new Vector4(0.35f, 0.9f, 0.5f, 1f)
                : new Vector4(0.96f, 0.68f, 0.25f, 1f),
            missingTypes == 0
                ? (frameRows.Count == 0 ? Loc.L("全工程の必要素材が揃っています。", "All phase materials are available.")
                    : Loc.L("集計済みの調達素材に不足はありません。フレームの交換数は「製作計画」で確認できます。", "All resolved procurement materials are in stock. See Plan for frame exchanges."))
                : Loc.L($"{missingTypes:N0}種類の素材が不足しています。",
                    $"{missingTypes:N0} material types are missing."));
        ImGui.SameLine();
        ImGui.Checkbox(Loc.L("不足のみ##company-missing-only", "Missing only##company-missing-only"),
            ref companyMissingOnly);

        if (!ImGui.CollapsingHeader(Loc.L("調達素材（交換用の新規製作分を含む）", "Materials to procure, including exchange crafts"),
                ImGuiTreeNodeFlags.DefaultOpen))
            return;
        var collection = plugin.AccountDelivery;
        ImGui.TextWrapped("操作中のキャラの全リテイナーから、調達リストの素材を所持数すべて取り出します。ホームワールドの呼び鈴の近くで開始してください。");
        if (collection.ProcurementCollection)
        {
            ImGui.TextWrapped(collection.Status);
            if (ImGui.Button("調達素材の回収を停止")) collection.Stop();
        }
        else
        {
            ImGui.BeginDisabled(collection.Running || collection.DiscoveryActive || materials.Length == 0);
            if (RunButton("リテイナーからカバンにすべて移動"))
                collection.CollectProcurement(materials.Where(m => !m.IsCrystal).Select(m => m.ItemId));
            ImGui.EndDisabled();
            if (collection.ProcurementResult.Length > 0) ImGui.TextWrapped(collection.ProcurementResult);
        }
        if (!ImGui.BeginTable("company-recipe-materials", 5,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn(Loc.L("素材", "Material"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn(Loc.L("区分", "Type"), ImGuiTableColumnFlags.WidthFixed, 90 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("必要／所持", "Need / owned"), ImGuiTableColumnFlags.WidthFixed,
            105 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("不足", "Missing"), ImGuiTableColumnFlags.WidthFixed,
            70 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("保管場所", "Locations"), ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableHeadersRow();
        foreach (var material in materials.Where(x => !x.IsCrystal))
        {
            if (companyMissingOnly && material.Missing == 0) continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (ImGui.Selectable($"{material.Name}##company-material-{material.ItemId}",
                    selectedCompanyBreakdownItemId == material.ItemId))
            {
                selectedCompanyBreakdownItemId = material.ItemId;
                ImGui.SetClipboardText(material.Name);
            }
            DrawCopyItemTooltip();
            ImGui.TableNextColumn();
            ImGui.TextDisabled(material.Type);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{material.Required:N0} / {material.Owned:N0}");
            if (frameRows.Count > 0)
            {
                var direct = directCompanyMaterials.FirstOrDefault(x => x.ItemId == material.ItemId)?.Required ?? 0;
                if (material.Required > direct)
                    ImGui.TextDisabled($"直接 {direct:N0} ＋ 交換用 {material.Required - direct:N0}");
            }
            ImGui.TableNextColumn();
            if (material.Missing > 0)
                ImGui.TextColored(new Vector4(0.96f, 0.42f, 0.38f, 1f), material.Missing.ToString("N0"));
            else ImGui.TextColored(new Vector4(0.35f, 0.9f, 0.5f, 1f), "0");
            ImGui.TableNextColumn();
            if (material.Locations.Count == 0) ImGui.TextDisabled("—");
            else ItemLocationDisplay.Draw(material.Locations);
        }
        ImGui.EndTable();

        if (selectedCompanyBreakdownItemId != 0)
            DrawCompanyMaterialBreakdown(selectedCompanyBreakdownItemId,
                materials.FirstOrDefault(x => x.ItemId == selectedCompanyBreakdownItemId)?.Missing ?? 0);

    }

    private void DrawCompanyRawMaterials()
    {
        var rawMaterials = companyRawMaterialsCache;
        ImGui.Spacing();
        if (!ImGui.CollapsingHeader(Loc.L("一次素材まで分解", "Expanded to raw materials"),
                ImGuiTreeNodeFlags.DefaultOpen))
            return;
        ImGui.TextDisabled(Loc.L(
            "納品素材の不足分を通常レシピで再帰展開しています。クリスタル類は表示しません。",
            "Recursively expands missing supply materials through normal recipes. Crystals are hidden."));
        ImGui.SameLine();
        ImGui.Checkbox(Loc.L("不足のみ##company-raw-missing", "Missing only##company-raw-missing"), ref companyRawMissingOnly);
        DrawCompanyMaterialTable("company-raw-materials",
            rawMaterials.Where(x => !x.IsCrystal).ToArray(), companyRawMissingOnly);
    }

    private readonly Dictionary<uint,int> reusableParts = new();
    private readonly List<(CompanyMaterial Frame, uint Part, int Exchange, int Craft)> frameRows = new();
    private CompanyMaterial[] directCompanyMaterials = [];

    private static void AddCompanySupplies(CompanyCraftSequence sequence, int craftCount, Dictionary<uint,int> requiredItems)
    {
        foreach (var partRef in sequence.CompanyCraftPart)
        {
            if (partRef.RowId == 0) continue;
            foreach (var processRef in partRef.Value.CompanyCraftProcess)
            {
                if (processRef.RowId == 0) continue;
                var process = processRef.Value;
                for (var supplyIndex = 0; supplyIndex < process.SupplyItem.Count; supplyIndex++)
                {
                    var supplyRef = process.SupplyItem[supplyIndex];
                    if (supplyRef.RowId == 0 || supplyRef.Value.Item.RowId == 0) continue;
                    var quantity = checked((int)process.SetQuantity[supplyIndex] *
                        (int)process.SetsRequired[supplyIndex] * craftCount);
                    if (quantity <= 0) continue;
                    SubmarineFramePlan.Add(requiredItems, supplyRef.Value.Item.RowId, quantity);
                }
            }
        }
    }

    private CompanyMaterial[] CompanyRows(Dictionary<uint,int> requiredItems) =>
        requiredItems.Select(pair =>
            {
                var item = Plugin.DataManager.GetExcelSheet<Item>().GetRow(pair.Key);
                var locations = plugin.ItemInventory.Search(pair.Key.ToString());
                var owned = locations.Sum(row => row.Quantity);
                return new CompanyMaterial(pair.Key, item.Name.ToString(), ClassifyCompanyMaterial(item),
                    IsCrystalMaterial(item), pair.Value, owned,
                    Math.Max(0, pair.Value - owned), locations);
            }).OrderByDescending(x => x.Missing > 0)
              .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    // Process parents before children so shared ingredient demand is combined before rounding or spending stock.
    private Dictionary<uint,int> companyMaterialDemand = new();
    private Dictionary<uint,int> ExpandProcurement(CompanyMaterial[] materials, out Dictionary<uint,int> demand)
    {
        var order = new List<uint>();
        var seen = new HashSet<uint>();
        void Visit(uint id)
        {
            if (!seen.Add(id)) return;
            if (NormalRecipes.TryGetValue(id, out var recipe))
                foreach (var ingredient in recipe.Ingredient)
                    if (ingredient.RowId != 0) Visit(ingredient.RowId);
            order.Add(id);
        }
        demand = materials.Where(m => !m.IsCrystal).ToDictionary(m => m.ItemId, m => m.Required);
        foreach (var id in demand.Keys) Visit(id);
        var leaves = new Dictionary<uint,int>();
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var id = order[i];
            var needed = demand.GetValueOrDefault(id);
            if (needed == 0) continue;
            if (!NormalRecipes.TryGetValue(id, out var recipe)) { leaves[id] = needed; continue; }
            var stock = plugin.ItemInventory.Search(id.ToString()).Sum(row => row.Quantity);
            var missing = Math.Max(0, needed - stock);
            var crafts = checked((missing + (int)recipe.AmountResult - 1) / (int)recipe.AmountResult);
            for (int n = 0; crafts > 0 && n < recipe.Ingredient.Count; n++)
                if (recipe.Ingredient[n].RowId != 0)
                    SubmarineFramePlan.Add(demand, recipe.Ingredient[n].RowId, checked(crafts * (int)recipe.AmountIngredient[n]));
        }
        return leaves;
    }

    private void PreparePlanDelivery(IEnumerable<CompanyMaterial> materials)
    {
        var sheet = Plugin.DataManager.GetExcelSheet<Item>();
        var available = materials.Where(m => !m.IsCrystal && m.Required > 0 &&
            m.Locations.Any(x => x.Quantity > 0 && x.StorageKind is
                ItemStorageKind.Inventory or ItemStorageKind.Saddlebag or ItemStorageKind.Retainer) &&
            sheet.TryGetRow(m.ItemId, out var row) && !row.IsUntradable).ToArray();
        if (available.Length == 0)
        {
            planDeliveryMessage = Loc.L("所持品・チョコボかばん・リテイナーに、受け渡せる素材の保存済み在庫がありません。",
                "No tradable materials recorded in bags, saddlebags or retainers.");
            return;
        }
        planDeliveryMessage = "";
        deliveryItems.Clear();
        foreach (var m in available) SelectTradeItem(m.ItemId, m.Name);
        deliveryQuery = "";
        deliveryMatches = [];
        openPlanDelivery = true;
        SelectSection(MainSection.Items);
    }

    private Dictionary<uint, Recipe> NormalRecipes => normalRecipeByResultItem ??=
        Plugin.DataManager.GetExcelSheet<Recipe>()
            .Where(x => x.ItemResult.RowId != 0 && x.AmountResult > 0)
            .GroupBy(x => x.ItemResult.RowId)
            .ToDictionary(x => x.Key, x => x.First());

    private bool HasNormalRecipe(uint itemId) => NormalRecipes.ContainsKey(itemId);

    private string ClassifyCompanyMaterial(Item item)
    {
        var name = item.Name.ToString();
        if (IsCrystalMaterial(item))
            return Loc.L("クリスタル類", "Crystal");
        if (name.Contains("フレーム", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(" Frame", StringComparison.OrdinalIgnoreCase))
            return Loc.L("フレーム", "Frame");
        return HasNormalRecipe(item.RowId)
            ? Loc.L("中間素材", "Intermediate")
            : Loc.L("一次素材", "Raw");
    }

    private static bool IsCrystalMaterial(Item item)
    {
        var name = item.Name.ToString();
        var category = item.ItemUICategory.RowId == 0 ? string.Empty : item.ItemUICategory.Value.Name.ToString();
        return category.Contains("クリスタル", StringComparison.OrdinalIgnoreCase) ||
               category.Contains("Crystal", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("シャード", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("クリスタル", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("クラスター", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Shard", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Crystal", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Cluster", StringComparison.OrdinalIgnoreCase);
    }

    private void ExpandToRawMaterials(uint itemId, int quantity, Dictionary<uint, int> totals, HashSet<uint> path)
    {
        if (quantity <= 0) return;
        if (!NormalRecipes.TryGetValue(itemId, out var recipe) || !path.Add(itemId))
        {
            totals.TryGetValue(itemId, out var current);
            totals[itemId] = checked(current + quantity);
            return;
        }
        var crafts = checked((quantity + (int)recipe.AmountResult - 1) / (int)recipe.AmountResult);
        for (var index = 0; index < recipe.Ingredient.Count; index++)
        {
            var ingredient = recipe.Ingredient[index];
            var amount = recipe.AmountIngredient[index];
            if (ingredient.RowId == 0 || amount == 0) continue;
            ExpandToRawMaterials(ingredient.RowId, checked(crafts * (int)amount), totals, path);
        }
        path.Remove(itemId);
    }

    private CompanyMaterial[]? linkedPlan;
    private readonly List<(string Supply, string Via, string Raw)> recipeLinks = new();

    private void DrawCompanyRecipeLinks(CompanyMaterial[] materials)
    {
        if (!ImGui.CollapsingHeader(Loc.L("納品素材と一次素材の関係", "Supply and raw material relationships"))) return;
        var sheet = Plugin.DataManager.GetExcelSheet<Item>();
        if (!ReferenceEquals(linkedPlan,materials))
        {
            var stockLabels = new Dictionary<uint,string>();
            string WithStock(uint id)
            {
                if (stockLabels.TryGetValue(id, out var label)) return label;
                var owned = plugin.ItemInventory.Search(id.ToString()).Where(x => x.ItemId == id).Sum(x => x.Quantity);
                var need = companyMaterialDemand.GetValueOrDefault(id);
                var balance = owned - need;
                var status = balance < 0 ? Loc.L($"不足 {-balance:N0}", $"Short {-balance:N0}")
                    : balance > 0 ? Loc.L($"余り {balance:N0}", $"Surplus {balance:N0}")
                    : need == 0 ? Loc.L("追加不要", "Not needed") : Loc.L("ちょうど", "Exact");
                return stockLabels[id] = $"{sheet.GetRow(id).Name}  [{status}]\n{Loc.L("必要", "Need")} {need:N0} ／ {Loc.L("所持", "Owned")} {owned:N0}";
            }
            recipeLinks.Clear();
            var path = new List<uint>();
            void Visit(uint supply, uint id)
            {
                if (path.Contains(id) || !sheet.TryGetRow(id, out var item) || IsCrystalMaterial(item)) return;
                path.Add(id);
                if (NormalRecipes.TryGetValue(id,out var recipe))
                {
                    for (int n = 0; n < recipe.Ingredient.Count; n++)
                        if (recipe.Ingredient[n].RowId != 0 && recipe.AmountIngredient[n] > 0)
                            Visit(supply,recipe.Ingredient[n].RowId);
                }
                else
                {
                    var via = string.Join(" → ",path.Skip(1).SkipLast(1).Reverse().Select(WithStock));
                    recipeLinks.Add((WithStock(supply),via,WithStock(id)));
                }
                path.RemoveAt(path.Count-1);
            }
            foreach (var material in materials) Visit(material.ItemId,material.ItemId);
            recipeLinks.Sort((left,right) =>
            {
                int result = string.Compare(left.Supply,right.Supply,StringComparison.CurrentCulture);
                if (result == 0) result = string.Compare(left.Raw,right.Raw,StringComparison.CurrentCulture);
                return result == 0 ? string.Compare(left.Via,right.Via,StringComparison.CurrentCulture) : result;
            });
            linkedPlan = materials;
        }
        ImGui.TextWrapped(Loc.L("必要数は計画全体の合計、所持数は全キャラの保存済み在庫です。同じ素材の数値は各行に共通です。", "Quantities are totals for the plan and recorded stock across characters. Repeated materials show the same totals."));
        if (!ImGui.BeginTable("##company-recipe-links",3,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(Loc.L("納品・調達素材", "Supply material"));
        ImGui.TableSetupColumn(Loc.L("途中で作る素材", "Intermediate materials"));
        ImGui.TableSetupColumn(Loc.L("一次素材", "Raw material"));
        ImGui.TableHeadersRow();
        foreach (var link in recipeLinks)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextWrapped(link.Supply);
            ImGui.TableNextColumn();
            if (link.Via.Length == 0) ImGui.TextDisabled("—");
            else ImGui.TextWrapped(link.Via);
            ImGui.TableNextColumn(); ImGui.TextWrapped(link.Raw);
        }
        ImGui.EndTable();
    }

    private void DrawCompanyMaterialBreakdown(uint itemId, int missing)
    {
        if (!NormalRecipes.TryGetValue(itemId, out var recipe) || missing <= 0) return;
        var item = Plugin.DataManager.GetExcelSheet<Item>().GetRow(itemId);
        if (!ImGui.TreeNode(Loc.L($"{item.Name} の内訳（不足 {missing:N0}）##company-breakdown-{itemId}",
                $"{item.Name} breakdown (missing {missing:N0})##company-breakdown-{itemId}"))) return;
        var direct = new Dictionary<uint, int>();
        var crafts = (missing + (int)recipe.AmountResult - 1) / (int)recipe.AmountResult;
        for (var index = 0; index < recipe.Ingredient.Count; index++)
        {
            var ingredient = recipe.Ingredient[index];
            if (ingredient.RowId != 0 && recipe.AmountIngredient[index] != 0)
                direct[ingredient.RowId] = crafts * (int)recipe.AmountIngredient[index];
        }
        foreach (var pair in direct)
        {
            var ingredientItem = Plugin.DataManager.GetExcelSheet<Item>().GetRow(pair.Key);
            if (IsCrystalMaterial(ingredientItem)) continue;
            var ingredientName = ingredientItem.Name.ToString();
            ImGui.Bullet();
            ImGui.SameLine();
            DrawCopyableItemName($"{ingredientName} ×{pair.Value:N0}",
                $"breakdown-material-{itemId}-{pair.Key}", ingredientName);
        }
        ImGui.TreePop();
    }

    private void DrawCompanyMaterialTable(string id, IReadOnlyList<CompanyMaterial> materials, bool missingOnly)
    {
        if (!ImGui.BeginTable(id, 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH |
                ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn(Loc.L("素材", "Material"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn(Loc.L("区分", "Type"), ImGuiTableColumnFlags.WidthFixed, 90 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("必要／所持", "Need / owned"), ImGuiTableColumnFlags.WidthFixed, 105 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("不足", "Missing"), ImGuiTableColumnFlags.WidthFixed, 70 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(Loc.L("保管場所", "Locations"), ImGuiTableColumnFlags.WidthStretch, 2f);
        ImGui.TableHeadersRow();
        foreach (var material in materials)
        {
            if (missingOnly && material.Missing == 0) continue;
            ImGui.TableNextRow(); ImGui.TableNextColumn();
            DrawCopyableItemName(material.Name, $"raw-material-{material.ItemId}");
            ImGui.TableNextColumn(); ImGui.TextDisabled(material.Type);
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{material.Required:N0} / {material.Owned:N0}");
            ImGui.TableNextColumn();
            if (material.Missing > 0) ImGui.TextColored(new Vector4(0.96f, 0.42f, 0.38f, 1f), material.Missing.ToString("N0"));
            else ImGui.TextColored(new Vector4(0.35f, 0.9f, 0.5f, 1f), "0");
            ImGui.TableNextColumn();
            if (material.Locations.Count == 0) ImGui.TextDisabled("—");
            else ItemLocationDisplay.Draw(material.Locations);
        }
        ImGui.EndTable();
    }

    private static void DrawCopyableItemName(string name, string id, string? clipboardName = null)
    {
        if (ImGui.Selectable($"{name}##{id}")) ImGui.SetClipboardText(clipboardName ?? name);
        DrawCopyItemTooltip();
    }

    private static void DrawCopyableItemText(string name)
    {
        ImGui.TextUnformatted(name);
        CopyItemNameOnClick(name);
    }

    private static void CopyItemNameOnClick(string name)
    {
        if (ImGui.IsItemClicked()) ImGui.SetClipboardText(name);
        DrawCopyItemTooltip();
    }

    private static void DrawCopyItemTooltip()
    {
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Loc.L("クリックでアイテム名をコピー", "Click to copy item name"));
    }

    private static int PlanSignature(IEnumerable<(uint Id, int Quantity)> entries)
    {
        var hash = new HashCode();
        foreach (var entry in entries)
        {
            hash.Add(entry.Id);
            hash.Add(entry.Quantity);
        }
        return hash.ToHashCode();
    }

    private sealed class CompanyCraftPlanEntry(uint sequenceId, int quantity)
    {
        public uint SequenceId { get; } = sequenceId;
        public int Quantity { get; set; } = quantity;
    }

    private sealed class RecipePlanEntry(uint recipeId, int craftCount)
    {
        public uint RecipeId { get; } = recipeId;
        public int CraftCount { get; set; } = craftCount;
    }

    private sealed record RecipeMaterial(uint ItemId, string Name, bool IsCrystal,
        int Required, int Owned, int Missing,
        IReadOnlyList<StoredItemRecord> Locations);

    private sealed record CompanyMaterial(uint ItemId, string Name, string Type, bool IsCrystal,
        int Required, int Owned, int Missing,
        IReadOnlyList<StoredItemRecord> Locations);
}
