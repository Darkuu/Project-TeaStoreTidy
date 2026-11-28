# Upgrade assets

Each `.asset` in this folder is a reusable perk definition. Create another with
**Assets > Create > Tea Store Tidy > Skill Perk**, then set its display name,
description, point cost, effect, and amount.

To add a perk to progression, select the `PlacementProgressTracker` in the
MainGame scene and drag the perk asset into the desired tree's **Perks** list.
The first perk unlocks once. Every perk after it repeats in list order as the
player completes more matching placement spots.

`Effect Amount` is used for inventory capacity. Other effects use `Effect
Value`: seconds for scent duration/recovery and sprint stamina, world units for
scent range and sprint speed, number of targets for extra scent trails, or
stamina per second for sprint recharge.
