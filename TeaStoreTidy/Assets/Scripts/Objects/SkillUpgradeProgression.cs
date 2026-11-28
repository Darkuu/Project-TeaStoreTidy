using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Calculates placement-earned perk unlocks and applies their combined player
/// bonuses. 
/// </summary>
public static class SkillUpgradeProgression
{
    public sealed class TreeProgress
    {
        public int points;
        public int firstUnlocks;
        public int repeatUnlocks;
        public int pointsToNext;
    }

    public static Dictionary<string, TreeProgress> CalculateProgress(
        PlacementSpot[] spots,
        SkillTreeDefinition[] trees)
    {
        var result = new Dictionary<string, TreeProgress>(StringComparer.OrdinalIgnoreCase);
        if (spots != null)
        {
            foreach (PlacementSpot spot in spots)
            {
                if (spot == null)
                    continue;

                string name = spot.SkillTree;
                if (!result.TryGetValue(name, out TreeProgress progress))
                {
                    progress = new TreeProgress();
                    result.Add(name, progress);
                }

                if (spot.IsComplete)
                    progress.points += spot.SkillPointsOnComplete;
            }
        }

        if (trees != null)
        {
            foreach (SkillTreeDefinition tree in trees)
            {
                if (tree == null || string.IsNullOrWhiteSpace(tree.name))
                    continue;
                if (!result.TryGetValue(tree.name.Trim(), out TreeProgress progress))
                    progress = new TreeProgress();
                CalculateTreeProgress(tree, progress.points, out progress.firstUnlocks,
                    out progress.repeatUnlocks, out progress.pointsToNext);
                result[tree.name.Trim()] = progress;
            }
        }

        return result;
    }

    public static void ApplyEffects(
        SkillTreeDefinition[] trees,
        Dictionary<string, TreeProgress> progressByTree,
        PlayerInventory inventory,
        ScentTrailPower scentTrail,
        FirstPersonController playerController)
    {
        int inventoryBonus = 0;
        bool scentUnlocked = false;
        float scentDuration = 0f, scentRange = 0f, scentCooldown = 0f;
        int scentExtraTrails = 0;
        float sprintStamina = 0f, sprintRecharge = 0f, sprintSpeed = 0f;

        if (trees != null)
        {
            foreach (SkillTreeDefinition tree in trees)
            {
                if (tree == null || string.IsNullOrWhiteSpace(tree.name) ||
                    tree.perks == null || tree.perks.Length == 0)
                    continue;

                int points = progressByTree != null &&
                    progressByTree.TryGetValue(tree.name.Trim(), out TreeProgress progress)
                        ? progress.points : 0;
                CalculateTreeProgress(tree, points, out int first, out int repeats, out _);

                for (int i = 0; i < tree.perks.Length; i++)
                {
                    SkillPerk perk = tree.perks[i];
                    if (perk == null)
                        continue;
                    int unlocked = i == 0 ? first : CountPerkUnlocks(tree, repeats, i);
                    if (perk.effect == SkillPerkEffect.IncreaseInventoryCapacity)
                    {
                        inventoryBonus += unlocked * Mathf.Max(1, perk.effectAmount);
                        continue;
                    }
                    if (unlocked <= 0)
                        continue;

                    float value = Mathf.Max(0f, perk.effectValue) * unlocked;
                    switch (perk.effect)
                    {
                        case SkillPerkEffect.UnlockScentTrail: scentUnlocked = true; break;
                        case SkillPerkEffect.ScentEffectDuration: scentDuration += value; break;
                        case SkillPerkEffect.ScentRange: scentRange += value; break;
                        case SkillPerkEffect.ScentRecoveryRate: scentCooldown += value; break;
                        case SkillPerkEffect.ScentExtraTrail: scentExtraTrails += Mathf.RoundToInt(value); break;
                        case SkillPerkEffect.SprintStamina: sprintStamina += value; break;
                        case SkillPerkEffect.SprintRechargeRate: sprintRecharge += value; break;
                        case SkillPerkEffect.SprintSpeed: sprintSpeed += value; break;
                    }
                }
            }
        }

        if (inventory != null)
            inventory.SetSkillCapacityBonus(inventoryBonus);
        if (scentTrail != null)
        {
            scentTrail.SetUnlocked(scentUnlocked);
            scentTrail.SetUpgrades(scentDuration, scentRange, scentCooldown, scentExtraTrails);
        }
        if (playerController != null)
            playerController.SetSprintUpgrades(sprintStamina, sprintRecharge, sprintSpeed);
    }

    public static void CalculateTreeProgress(
        SkillTreeDefinition tree, int points,
        out int firstUnlocks, out int repeatUnlocks, out int pointsToNext)
    {
        firstUnlocks = repeatUnlocks = pointsToNext = 0;
        if (tree == null || tree.perks == null || tree.perks.Length == 0)
            return;

        SkillPerk first = tree.perks[0];
        int firstCost = first != null ? Mathf.Max(1, first.pointsRequired) : 1;
        firstUnlocks = points >= firstCost ? 1 : 0;
        pointsToNext = firstUnlocks == 0 ? firstCost - points : 0;
        if (firstUnlocks == 0 || tree.perks.Length <= 1)
            return;

        int remaining = points - firstCost;
        int index = 1;
        while (tree.perks[index] != null && remaining >= GetPerkCost(tree.perks[index]))
        {
            remaining -= GetPerkCost(tree.perks[index]);
            repeatUnlocks++;
            index = index == tree.perks.Length - 1 ? 1 : index + 1;
        }
        pointsToNext = GetPerkCost(tree.perks[index]) - remaining;
    }

    private static int CountPerkUnlocks(SkillTreeDefinition tree, int repeatUnlocks, int index)
    {
        int cycleLength = tree.perks.Length - 1;
        int firstOccurrence = index - 1;
        return repeatUnlocks <= firstOccurrence
            ? 0
            : 1 + (repeatUnlocks - 1 - firstOccurrence) / cycleLength;
    }

    private static int GetPerkCost(SkillPerk perk) =>
        perk != null ? Mathf.Max(1, perk.pointsRequired) : 1;
}
