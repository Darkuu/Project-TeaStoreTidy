using UnityEngine;

/// <summary>Reusable authored upgrade data referenced by skill tree definitions.</summary>
[CreateAssetMenu(fileName = "New Skill Perk", menuName = "Tea Store Tidy/Skill Perk")]
public sealed class SkillPerk : ScriptableObject
{
    [TextArea] public string description;
    [Min(1)] public int pointsRequired = 1;
    public SkillPerkEffect effect;
    [Min(1)] public int effectAmount = 1;
    [Tooltip("Per-unlock amount: seconds for duration/recovery/stamina, world units for range/speed, targets for extra trails, or stamina per second for recharge.")]
    [Min(0f)] public float effectValue = 1f;
}
