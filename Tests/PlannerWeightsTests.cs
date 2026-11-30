using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using WaylithMinds.Colony;
using WaylithMinds.Minds;
using Xunit;

namespace WaylithMinds.Tests;

public class PlannerWeightsTests
{
    [Fact]
    public void EveryWeightInTheFileReachesItsField()
    {
        WaylithMinds.MindsMod.RootDir = TestPaths.ModRoot;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.ModRoot, "Minds", "planner_weights.json")));
        Assert.Equal("minds-planner-weights-v2", doc.RootElement.GetProperty("format").GetString());
        AssertGroup(doc.RootElement, "build", PlannerWeights.Build);
        AssertGroup(doc.RootElement, "work", PlannerWeights.Work);
        AssertGroup(doc.RootElement, "schedule", PlannerWeights.Schedule);
        AssertGroup(doc.RootElement, "supply", PlannerWeights.Supply);
        AssertGroup(doc.RootElement, "crisis", PlannerWeights.Crisis);
        AssertGroup(doc.RootElement, "concern", PlannerWeights.Concern);
        AssertGroup(doc.RootElement, "deliberation", PlannerWeights.Deliberation);
    }

    [Fact]
    public void AnUnknownWeightKeyIsRefused()
    {
        string root = TestPaths.CopyMinds();
        try
        {
            string path = Path.Combine(root, "Minds", "planner_weights.json");
            string json = File.ReadAllText(path);
            string typo = json.Replace("\"search_radius\": 30,", "\"search_radius\": 30,\n    \"search_radiu\": 30,");
            Assert.NotEqual(json, typo);
            File.WriteAllText(path, typo);
            InvalidDataException error = Assert.Throws<InvalidDataException>(() => Load(path));
            Assert.Contains("search_radiu", error.Message);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ASteadyColonyFiresNoConcern()
    {
        WaylithMinds.MindsMod.RootDir = TestPaths.ModRoot;
        var steady = new ConcernInputs
        {
            Colonists = 5,
            NutritionDays = 10f,
            Meals = 40,
            MealsWanted = 50,
            RawOpen = true,
            MealStockpile = true,
            Stove = true,
            CookBill = true,
            StoveFuel = 0.8f,
            HasStockpile = true,
            Sheltered = true,
            CanStartRoom = true,
            KitchenRoom = true,
            DiningRoom = true,
            HospitalRoom = true,
            WorkshopRoom = true,
            Wood = 150,
            WoodWanted = 200,
            FoodStockDays = 10f,
            FoodOptions = 2,
            Medicine = 5,
            ApparelBill = true,
            AverageMood = 0.6f,
            Unarmed = true,
        };
        ConcernWeights weights = PlannerWeights.Concern;
        foreach (string kind in Concerns.Kinds)
        {
            float utility = Concerns.Base(kind, steady, weights, PlannerWeights.Supply, PlannerWeights.Crisis, PlannerWeights.Schedule);
            float threshold = Concerns.Threshold(kind, weights);
            Assert.True(utility < threshold, $"{kind} fires in a steady colony: utility {utility} against threshold {threshold}");
        }
    }

    [Fact]
    public void FoodConcernFollowsTheFoodObjective()
    {
        WaylithMinds.MindsMod.RootDir = TestPaths.ModRoot;
        ConcernWeights weights = PlannerWeights.Concern;
        var desert = new ConcernInputs
        {
            Colonists = 5,
            NutritionDays = 0.4f,
            FoodStockDays = 0.4f,
            FoodShortDays = 8f,
            FoodDemand = 1f,
            FoodOptions = 1,
        };
        float asking = Concerns.Base(Concerns.Food, desert, weights, PlannerWeights.Supply, PlannerWeights.Crisis, PlannerWeights.Schedule);
        Assert.True(asking >= Concerns.Threshold(Concerns.Food, weights), "a colony with no food kept the food concern silent while it starved");
        desert.FoodOptions = 0;
        float blocked = Concerns.Base(Concerns.Food, desert, weights, PlannerWeights.Supply, PlannerWeights.Crisis, PlannerWeights.Schedule);
        Assert.True(blocked < Concerns.Threshold(Concerns.Food, weights), $"a colony with no feasible food action kept asking: utility {blocked}");
        desert.FoodOptions = 1;
        desert.FoodDemand = 0.05f;
        float covered = Concerns.Base(Concerns.Food, desert, weights, PlannerWeights.Supply, PlannerWeights.Crisis, PlannerWeights.Schedule);
        Assert.True(covered < Concerns.Threshold(Concerns.Food, weights), $"a colony a few hours short re-armed every pawn onto food: utility {covered}");
    }

    [Fact]
    public void ARoleClaimIsRefusedWhenItCostsMoreMoodThanItRelieves()
    {
        WaylithMinds.MindsMod.RootDir = TestPaths.ModRoot;
        float margin = PlannerWeights.Deliberation.RoleMoodMargin;
        const float holderCost = 12f + 4f;
        Assert.False(Concerns.RolePays(0f, 0f, holderCost, 0.4f, margin), "a role no believer missed yet, a leader or a guide before day ten, was taken");
        Assert.True(Concerns.RolePays(5f * 5, 5f, holderCost, 0.4f, margin), "a steady colonist was refused a moral guide five believers missed");
        Assert.False(Concerns.RolePays(5f * 5, 5f, holderCost, 0.15f, margin), "a colonist whose traits keep it near a break took a role that would push it under its margin");
        Assert.False(Concerns.RolePays(5f * 2, 5f, holderCost, 0.4f, margin), "two believers' relief was judged to outweigh the holder's cost");
    }

    [Fact]
    public void AnUnbeatablePredatorLeavesNoChargeToSample()
    {
        PostureContract.Load(TestPaths.ModRoot);
        var scores = new float[PostureContract.ActionCount];
        scores[PostureContract.Charge] = 5f;
        float[] barred = PosturePolicies.Weights(scores, PosturePolicies.AggressionBarred(false), 1f, out float total);
        Assert.True(barred[PostureContract.Charge] == 0f && barred[PostureContract.Advance] == 0f && barred[PostureContract.Focus] == 0f, "an unbeatable predator left an aggressive action to sample");
        Assert.True(total > 0f && barred[PostureContract.Hold] > 0f, "the mask left nothing to sample");
        float[] hunting = PosturePolicies.Weights(scores, PosturePolicies.HoldFire(false), 1f, out _);
        Assert.True(hunting[PostureContract.Hold] == 0f && hunting[PostureContract.Fallback] == 0f && hunting[PostureContract.Charge] == 0f && hunting[PostureContract.Flee] > 0f, "a hunting predator left a firing action to sample");
        float[] open = PosturePolicies.Weights(scores, PosturePolicies.AggressionBarred(true), 1f, out _);
        Assert.True(open[PostureContract.Charge] > 0f, "a beatable animal lost the charge action");
    }

    [Fact]
    public void AHuntedColonistRunsAndFightsOnlyWhenCaught()
    {
        PostureContract.Load(TestPaths.ModRoot);
        var scores = new float[PostureContract.ActionCount];
        scores[PostureContract.HideTend] = 5f;
        float[] chased = PosturePolicies.Weights(scores, PosturePolicies.PredatorBar(false, true, false, false, true, true), 1f, out float total);
        Assert.True(chased[PostureContract.HideTend] == 0f, "a hunted colonist could still hide in place");
        Assert.True(total > 0f && chased[PostureContract.Flee] == total, "a hunted colonist out of reach kept an action besides FLEE");
        float[] caught = PosturePolicies.Weights(scores, PosturePolicies.PredatorBar(false, true, true, false, false, true), 1f, out _);
        Assert.True(caught[PostureContract.Hold] > 0f && caught[PostureContract.Charge] > 0f && caught[PostureContract.HideTend] == 0f, "a caught colonist that cannot get away was not allowed to fight back");
        float[] unarmed = PosturePolicies.Weights(scores, PosturePolicies.PredatorBar(false, true, true, false, false, false), 1f, out _);
        Assert.True(unarmed[PostureContract.Hold] == 0f && unarmed[PostureContract.Charge] > 0f, "an unarmed caught colonist stood still to be eaten instead of fighting back");
        float[] outrun = PosturePolicies.Weights(scores, PosturePolicies.PredatorBar(false, true, true, true, false, true), 1f, out _);
        Assert.True(outrun[PostureContract.Hold] == 0f && outrun[PostureContract.Charge] == 0f, "a colonist able to outrun the predator to a room stopped to fight");
        float[] bystander = PosturePolicies.Weights(scores, PosturePolicies.PredatorBar(false, false, false, false, false, true), 1f, out _);
        Assert.True(bystander[PostureContract.Hold] == 0f && bystander[PostureContract.HideTend] > 0f, "a bystander of a hunt lost hiding or kept a firing action");
    }

    private static void AssertGroup(JsonElement root, string name, object group)
    {
        Assert.NotNull(group);
        JsonElement element = root.GetProperty(name);
        Assert.True(element.TryGetProperty("def", out JsonElement def) && def.ValueKind == JsonValueKind.String && def.GetString().Length > 0, $"{name} has no def string");
        Type type = group.GetType();
        foreach (JsonProperty entry in element.EnumerateObject())
        {
            if (entry.Name == "def")
            {
                continue;
            }
            FieldInfo field = type.GetField(Pascal(entry.Name));
            Assert.True(field != null, $"{name}.{entry.Name} has no field");
            object value = field.GetValue(group);
            if (value is Dictionary<string, Dictionary<string, float>> nested)
            {
                Assert.Equal(entry.Value.EnumerateObject().Count(), nested.Count);
                continue;
            }
            if (value is Dictionary<string, float> table)
            {
                Assert.Equal(entry.Value.EnumerateObject().Count(), table.Count);
                continue;
            }
            Assert.Equal(entry.Value.GetSingle(), Convert.ToSingle(value, CultureInfo.InvariantCulture), 5);
        }
        foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.True(element.TryGetProperty(Snake(field.Name), out _), $"{name}.{field.Name} has no weight in the file");
        }
    }

    private static void Load(string path)
    {
        MethodInfo method = typeof(PlannerWeights).GetMethod("Load", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        try
        {
            method.Invoke(null, new object[] { path });
        }
        catch (TargetInvocationException e)
        {
            throw e.InnerException;
        }
    }

    private static string Pascal(string snake)
    {
        return string.Concat(snake.Split('_').Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1)));
    }

    private static string Snake(string name)
    {
        var text = new StringBuilder();
        foreach (char c in name)
        {
            if (char.IsUpper(c) && text.Length > 0)
            {
                text.Append('_');
            }
            text.Append(char.ToLowerInvariant(c));
        }
        return text.ToString();
    }
}
