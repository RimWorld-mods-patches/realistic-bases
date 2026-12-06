using System;
using System.Collections.Generic;
using RealisticBases.Planning;

internal static class P5ReadinessTests
{
    public static void Food()
    {
        Check(P5Readiness.FoodUnits(7, 1.6, 0.05) == 840);
        Check(P5Readiness.FoodUnits(7, 1.6, 0.9, 84) == 84);
        Check(P5Readiness.FoodUnits(4, 1.6, 0.05, 1280) == 1280);
        foreach (int residents in new[] { 4, 7, 9, 10, 12 })
            foreach (double nutrition in new[] { 0.05, 0.9, 1.8 })
                Check(P5Readiness.FoodUnits(residents, 1.6, nutrition) * nutrition + 0.00001 >= residents * 6.0);
    }
    public static void Combat()
    {
        Check(P5Readiness.ReloadReserve(30, 1, 1, 0.5, 60) == 180);
        Check(P5Readiness.ReloadReserve(90, 1, 1, 0.5, 180) == 180);
        Check(P5Readiness.ReloadReserve(60, 1, 1, 0.75, 80) == 80);
        Check(P5Readiness.ReloadReserve(30, 1, 1, 0.25, 120) == 360);
        var guns = new[] { new P5GunDuty("m1", "HE", 2, 1, 1), new P5GunDuty("m2", "HE", 2, 1, 1),
            new P5GunDuty("auto", "Steel", 20, 2, 180), new P5GunDuty("mini", "Steel", 20, 0.5, 60),
            new P5GunDuty("uranium", "Uranium", 20, 2, 60) };
        var insufficient = new P5CombatCoverage(guns, new Dictionary<string, int> { ["HE"] = 10, ["Steel"] = 75, ["Uranium"] = 60 });
        Check(!insufficient.Covered && insufficient.Inputs[0].Shortfall == 12);
        Check(insufficient.Inputs[1].Available == 315 && insufficient.Inputs[1].Demand == 300);
        var sufficient = new P5CombatCoverage(guns, new Dictionary<string, int> { ["HE"] = 22, ["Steel"] = 75, ["Uranium"] = 180 });
        Check(sufficient.Covered);
        // Shared loose stock is counted once, not copied for each gun.
        var shared = new P5CombatCoverage(new[] { new P5GunDuty("a", "Steel", 20, 1, 0),
            new P5GunDuty("b", "Steel", 20, 1, 0) }, new Dictionary<string, int> { ["Steel"] = 120 });
        Check(!shared.Covered && shared.Inputs[0].Shortfall == 120);
        CombatLoadedSupply();
        CombatFractionalDeficits();
    }

    private static void CombatLoadedSupply()
    {
        const string charges = "MortarBarrelCharges";
        var guns = new[] { new P5GunDuty("m1-barrel", charges, 2, 1, 20), new P5GunDuty("m2-barrel", charges, 2, 1, 4) };
        var loose = new Dictionary<string, int> { ["HE"] = 100 };
        var uneven = new P5CombatCoverage(guns, loose);
        P5InputCoverage input = uneven.Inputs[0];
        Check(input.Demand == 24 && input.Available == 24, "physical totals include all loaded charges of this input");
        Check(!uneven.Covered && input.Shortfall == 8 && input.LooseDemand == 8 && input.LooseAvailable == 0,
            "neither the other mortar's extra charges nor loose HE can cover the depleted barrel");

        loose[charges] = 7;
        var nearlyCovered = new P5CombatCoverage(guns, loose);
        Check(!nearlyCovered.Covered && nearlyCovered.Inputs[0].Shortfall == 1 && nearlyCovered.Inputs[0].LooseAvailable == 7,
            "seven loose charges leave a one-charge shortfall");
        loose[charges] = 8;
        var covered = new P5CombatCoverage(guns, loose);
        Check(covered.Covered && covered.Inputs[0].Shortfall == 0 && covered.Inputs[0].LooseAvailable == 8,
            "eight loose charges cover the depleted barrel");

        var loaded = new P5CombatCoverage(new[] { guns[0], new P5GunDuty("m2-barrel", charges, 2, 1, 13) },
            new Dictionary<string, int>());
        Check(loaded.Covered && loaded.Inputs[0].LooseDemand == 0, "individually overfilled guns need no loose charges");
    }

    private static void CombatFractionalDeficits()
    {
        var guns = new[] { new P5GunDuty("a", "Steel", 2, 1, 11.625), new P5GunDuty("b", "Steel", 2, 1, 11.75) };
        var fractional = new P5CombatCoverage(guns, new Dictionary<string, int> { ["Steel"] = 1 });
        Check(fractional.Covered && fractional.Inputs[0].LooseDemand == 0.625,
            "fractional deficits combine without rounding per gun");

        var tinyDeficits = new[] { new P5GunDuty("a", "Steel", 2, 1, 11.999994),
            new P5GunDuty("b", "Steel", 2, 1, 11.999994) };
        var empty = new Dictionary<string, int>();
        Check(new P5CombatCoverage(new[] { tinyDeficits[0] }, empty).Covered,
            "one small deficit is within the group tolerance");
        Check(!new P5CombatCoverage(tinyDeficits, empty).Covered, "two small deficits together exceed the group tolerance");
    }

    public static void Outage()
    {
        var actual = new P5OutageCoverage(650, 0, 300, 1);
        Check(actual.Covered && actual.RequiredWattDays == 163.75);
        Check(!new P5OutageCoverage(2000, 0, 300, 1).Covered);
        Check(!new P5OutageCoverage(2000, 0, 0, 0).Covered);
        Check(!new P5OutageCoverage(650, 0, 300, 1, reserveFloorWattDays: 200).Covered);
        Check(new P5OutageCoverage(2000, 2005, 0, 1).Covered);
    }
    private static void Check(bool value, string message = "P5 readiness contract failed")
    {
        if (!value) throw new Exception(message);
    }
}
