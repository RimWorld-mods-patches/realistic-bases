using System;
using System.Collections.Generic;
using System.Linq;
using RealisticBases.Planning;

internal static partial class Program
{
    private sealed class StubResearchProvider : IStageResearchProvider
    {
        private readonly Dictionary<string, SettlementTechStageLevel> map;
        public StubResearchProvider(Dictionary<string, SettlementTechStageLevel> map) => this.map = map;
        public bool IsResearchDone(SettlementTechStageLevel stage, string researchDefName) =>
            map.TryGetValue(researchDefName, out SettlementTechStageLevel min) && min <= stage;
    }

    private sealed class StubNutritionProvider : IResidentNutritionProvider
    {
        private readonly double rate;
        public StubNutritionProvider(double rate) => this.rate = rate;
        public double? GetDailyNutritionPerResident(SettlementTechStageLevel stage, double defaultDailyNutrition) => rate;
    }

    private static void ResearchProviderAddsStageResearch()
    {
        var projects = new[]
        {
            new CatalogResearch("Mod_Neo", TechTier.Neolithic, Array.Empty<string>()),
            new CatalogResearch("Mod_Med", TechTier.Medieval, new[] { "Mod_Neo" }),
            new CatalogResearch("Mod_Spacer", TechTier.Spacer, new[] { "Mod_Med" })
        };
        var provider = new StubResearchProvider(new Dictionary<string, SettlementTechStageLevel>(StringComparer.Ordinal)
        {
            ["Mod_Neo"] = SettlementTechStageLevel.Neolithic,
            ["Mod_Med"] = SettlementTechStageLevel.Medieval,
            ["Mod_Spacer"] = SettlementTechStageLevel.Spacer
        });

        SettlementTechStage vanillaMed = TechStageModel.Create(SettlementTechStageLevel.Medieval);
        SettlementTechStage unchanged = TechStageModel.ApplyResearchProviders(vanillaMed, projects, Array.Empty<IStageResearchProvider>());
        True(ReferenceEquals(vanillaMed, unchanged), "no providers leaves vanilla stage untouched");
        True(!vanillaMed.HasResearch("Mod_Med"), "vanilla stage does not include modded research");

        SettlementTechStage moddedMed = TechStageModel.ApplyResearchProviders(vanillaMed, projects, new IStageResearchProvider[] { provider });
        True(moddedMed.HasResearch("Mod_Neo") && moddedMed.HasResearch("Mod_Med"), "provider unlocks modded projects at stage");
        True(moddedMed.HasResearch("Smithing"), "provider stays additive with vanilla research table");
        True(!moddedMed.HasResearch("Mod_Spacer"), "higher-tier modded research stays locked");
        True(moddedMed.Digest != vanillaMed.Digest, "provider-supplied research is reflected in stage digest");
    }

    private static void NonElectricStageRejectsPoweredRoles()
    {
        var defs = new List<CatalogDef>(CoreCatalog.Defs.Where(d => d.DefName != "ElectricSmithy"));
        defs.Add(new CatalogDef("ElectricSmithy", CatalogCategory.Building, TechTier.Neolithic, Array.Empty<string>(),
            3, 1, new[] { "Metallic" }, 50, null, null, null, null, null, null,
            basePowerConsumption: 210, hasInteractionCell: true, interactionOffset: new GridPoint(0, -1),
            passability: CatalogPassability.PassThroughOnly, marketValue: 200, thingClass: "Building_WorkTable",
            designationCategory: "Production", supportsSeatedWork: true));
        TechCatalog modded = new TechCatalog("mod-non-electric", defs, CoreCatalog.Research);

        RoleResolutionSet neo = RoleResolver.Resolve(modded, TechStageModel.Create(SettlementTechStageLevel.Neolithic));
        True(neo.Get(SettlementRole.CraftSmithing).ChosenDefName != "ElectricSmithy",
            "neolithic rejects powered ElectricSmithy even without research prereqs");
        True(neo.Get(SettlementRole.CraftSmithing).Rejected.Any(r => r.Key == "ElectricSmithy" && r.Value == "requires_electricity"),
            "rejection records requires_electricity");

        RoleResolutionSet ind = RoleResolver.Resolve(modded, TechStageModel.Create(SettlementTechStageLevel.IndustrialEarly));
        True(ind.Get(SettlementRole.CraftSmithing).ChosenDefName == "ElectricSmithy",
            "industrial stage still allows powered ElectricSmithy");
    }

    private static void WeaponDowngradeIsOptInAndPreservesRole()
    {
        var defs = CoreCatalog.Defs.Select(d =>
            d.DefName == "Gun_AssaultRifle" || d.DefName == "Gun_SniperRifle"
                ? new CatalogDef(d.DefName, d.Category, d.TechLevel, d.ResearchPrerequisites, d.SizeX, d.SizeZ,
                    d.StuffCategories, d.CostStuffCount, d.CostList, d.StuffProvides, d.WeaponTags,
                    d.ApparelTags, d.ApparelLayers, d.ApparelBodyParts, d.BasePowerConsumption, d.Fuel,
                    d.FuelPerDay, d.HasInteractionCell, d.InteractionOffset, d.Passability,
                    marketValue: 1500, d.ThingClass, d.DesignationCategory, d.IsTrap, d.ProducedAt, d.Raw,
                    d.StackLimit, d.WorkToMake, d.TurretGunDefName, d.MinimumRange, d.MaximumRange,
                    d.FuelCapacity, d.FuelMultiplier, d.InitialFuelPercent,
                    d.FuelPerShot, d.FuelFactorByDifficulty, d.ExplosionRadius, d.CombatPower,
                    d.LinkableFacilities, d.FacilityMaxDistance, d.IsSittable, d.SupportsSeatedWork, d.SupportsQuality,
                    d.MaxItemsInCell, d.Nutrition, d.GrowFertility, d.GrowLightRadius, d.GlowRadius,
                    d.GlowStrength, d.BlocksLight, d.BlocksRoom)
                : d).ToList();
        TechCatalog pricey = new TechCatalog("mod-pricey-guns", defs, CoreCatalog.Research);
        SettlementTechStage stage = TechStageModel.Create(SettlementTechStageLevel.IndustrialMid);
        LayoutRequirements req = new LayoutRequirements(4, Industrial, HousingStandard.Barracks, Temperate, 0, 0, 0, stage: stage, equipmentValueLimit: 4200);
        LayoutEquipment eq = LayoutEquipment.Resolve(req, pricey, LayoutLocalResources.Default, 1, 1);

        // Default vanilla policy keeps standard degradation steps and rejects over-budget loadouts.
        SettlementLoadout defaultLoadout = LayoutLoadoutModel.Build(req, eq.Kit, pricey, 1, 2, false);
        True(!defaultLoadout.Success && defaultLoadout.Rejection == LayoutLoadoutModel.EquipmentBudgetExceeded,
            "default loadout does not downgrade weapons unless opted in");

        // Opt-in downgrade brings the loadout within budget without giving ranged roles melee weapons.
        SettlementLoadout downgraded = LayoutLoadoutModel.Build(req, eq.Kit, pricey, 1, 2, false, allowWeaponDowngrade: true);
        True(downgraded.Success, "opt-in weapon downgrade brings pricey modded catalog within budget");
        True(downgraded.Degradations.Contains("weapons_downgraded"), "weapons_downgraded recorded");
        True(downgraded.EquipmentValue <= 4200, "downgraded loadout respects budget");
        True(downgraded.Residents.Where(r => r.Role != LoadoutRole.MeleeReserve && r.Weapon != null)
            .All(r => !LayoutLoadoutModel.IsMelee(r.Weapon.DefName)),
            "ranged residents never downgrade to melee weapons");
    }

    private static void NoShelfStageSkipsDiningAndSplitsFloorStockpiles()
    {
        var defs = CoreCatalog.Defs.Where(d =>
            d.DefName != "Shelf" && d.DefName != "ShelfSmall" &&
            d.DefName != "Table2x2c" && d.DefName != "Table1x2c" &&
            d.DefName != "DiningChair" && d.DefName != "Stool").ToList();
        TechCatalog noShelf = new TechCatalog("mod-no-shelf", defs, CoreCatalog.Research);
        SettlementTechStage stage = TechStageModel.Create(SettlementTechStageLevel.Neolithic);
        LayoutRequirements req = new LayoutRequirements(8, Tribal, HousingStandard.Barracks, Temperate, 0, 0, 0, stage: stage);
        LayoutEquipment eq = LayoutEquipment.Resolve(req, noShelf, LayoutLocalResources.Default, 1, 1);
        LayoutDemandSet demand = LayoutDemandModel.Derive(req, eq.Kit, 1);
        True(demand.Rejections.Count == 0, "stage without table/seat/shelf derives cleanly");
        True(!demand.Rooms.Any(r => r.Kind == LayoutRoomKind.Dining), "dining skipped when table and seat unresolved");
        True(demand.Rooms.Count(r => r.Kind == LayoutRoomKind.Pantry) >= 2, "large floor-only pantry splits into smaller rooms");
        True(demand.Rooms.Count(r => r.Kind == LayoutRoomKind.Storage) >= 2, "large floor-only storage splits into smaller rooms");
    }

    private static void EvenSizeBenchPositiveInteractionOffset()
    {
        // A 3x2 bench with rear interaction offset (0, +2): occupied Z is [0, +1], so gap is 2 - 2/2 = 1 cell.
        var defs = new List<CatalogDef>(CoreCatalog.Defs.Where(d => d.DefName != "ElectricSmithy"));
        defs.Add(new CatalogDef("ElectricSmithy", CatalogCategory.Building, TechTier.Industrial, new[] { "Smithing", "Electricity" },
            3, 2, new[] { "Metallic" }, 50, null, null, null, null, null, null,
            basePowerConsumption: 210, hasInteractionCell: true, interactionOffset: new GridPoint(0, 2),
            passability: CatalogPassability.PassThroughOnly, marketValue: 200, thingClass: "Building_WorkTable",
            designationCategory: "Production", supportsSeatedWork: true));
        TechCatalog modded = new TechCatalog("mod-even-bench", defs, CoreCatalog.Research);
        SettlementTechStage stage = TechStageModel.Create(SettlementTechStageLevel.IndustrialEarly);
        LayoutRequirements req = new LayoutRequirements(4, Industrial, HousingStandard.Barracks, Temperate, 0, 0, 0, stage: stage);
        LayoutEquipment eq = LayoutEquipment.Resolve(req, modded, LayoutLocalResources.Default, 1, 1);
        True(eq.Rejection == null, "even-depth (0,+2) bench resolves without interaction offset rejection");
        LayoutFurnishResult furnished = LayoutFurnishing.Furnish(LayoutRoomKind.Workshop, 5, 5, 2, 1,
            LayoutDemandModel.FurnishContext(eq.Kit, req, false, null, 0));
        True(furnished.Success, "even-depth (0,+2) bench furnishes cleanly inside compact 5x5 workshop");
        LayoutLocalFixture bench = furnished.Fixtures.First(f => f.DefName == "ElectricSmithy");
        // Access cell must be immediately adjacent (Manhattan distance 1) to the 3x2 bench footprint, not 2 cells away.
        int minDist = bench.Cells.Min(c => Math.Abs(c.X - bench.Access[0].X) + Math.Abs(c.Z - bench.Access[0].Z));
        True(minDist == 1, "even-depth (0,+2) bench access cell has gap 1 (not off by one)");

        // A 3x2 bench with (0, +1) places its interaction cell inside the footprint (gap = 1 - 2/2 = 0) and must reject.
        var insideDefs = new List<CatalogDef>(CoreCatalog.Defs.Where(d => d.DefName != "ElectricSmithy"));
        insideDefs.Add(new CatalogDef("ElectricSmithy", CatalogCategory.Building, TechTier.Industrial, new[] { "Smithing", "Electricity" },
            3, 2, new[] { "Metallic" }, 50, null, null, null, null, null, null,
            basePowerConsumption: 210, hasInteractionCell: true, interactionOffset: new GridPoint(0, 1),
            passability: CatalogPassability.PassThroughOnly, marketValue: 200, thingClass: "Building_WorkTable",
            designationCategory: "Production", supportsSeatedWork: true));
        LayoutEquipment insideEq = LayoutEquipment.Resolve(req, new TechCatalog("mod-even-inside", insideDefs, CoreCatalog.Research), LayoutLocalResources.Default, 1, 1);
        True(insideEq.Rejection == LayoutEquipment.InteractionOffsetUnsupported + ":ElectricSmithy",
            "even-depth (0,+1) offset inside footprint rejects cleanly");
    }

    private static void NutritionProviderUpdatesFoodSupplyPlan()
    {
        double defaultRate = SettlementNutritionModel.ResolveDailyNutrition(
            SettlementTechStageLevel.IndustrialMid, P5Readiness.DefaultDailyNutrition, Array.Empty<IResidentNutritionProvider>());
        True(Math.Abs(defaultRate - P5Readiness.DefaultDailyNutrition) < 0.0001, "default nutrition unchanged with no providers");

        double moddedRate = SettlementNutritionModel.ResolveDailyNutrition(
            SettlementTechStageLevel.IndustrialMid, P5Readiness.DefaultDailyNutrition,
            new IResidentNutritionProvider[] { new StubNutritionProvider(2.4) });
        True(Math.Abs(moddedRate - 2.4) < 0.0001, "nutrition provider overrides daily rate");

        PhysicalSettlementProfile profile = P2ProfileCatalog.IndustrialTemperate;
        LayoutRequirements vanillaReq = LayoutRequirements.FromProfile(profile, Temperate);
        LayoutRequirements hungryReq = LayoutRequirements.FromProfile(profile, Temperate, dailyNutritionPerResident: moddedRate);
        True(hungryReq.DailyNutritionPerResident > vanillaReq.DailyNutritionPerResident, "requirements carry provider nutrition rate");
        True(hungryReq.FieldCells > vanillaReq.FieldCells, "crop acreage scales with provider nutrition rate");
    }
}
