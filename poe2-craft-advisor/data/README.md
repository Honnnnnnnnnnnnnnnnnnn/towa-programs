# PoE2 affix data (poe2db.tw)

`affixes.json` — normal explicit prefix/suffix pools by item class, for embedding
in the craft advisor: pick item class + ilvl, keep tiers with `ilvl <= item ilvl`.

- Source: https://poe2db.tw/tw/Modifiers (index) → per-item-class pages
  (e.g. https://poe2db.tw/tw/Gloves_str#ModifiersCalc, EN mirror `/us/Gloves_str`).
  Each class page embeds `new ModsView({...})` JSON in the HTML; the `normal`
  list is the regular explicit-mod pool. No separate JSON/API endpoint exists —
  the embedded object is the data source (fields: Name, Level, ModGenerationTypeID
  1=prefix/2=suffix, ModFamilyList, DropChance, str).
- Retrieved: 2026-12-29. poe2db.tw footer licence: CC BY-NC-SA 3.0.
  Factual game data only (names/tiers/ranges/ilvl/weights), HTML stripped,
  source URL kept per class (`source_tw` / `source_en`).
- EN + TC merged: `/us/` and `/tw/` lists verified entry-for-entry identical in
  Level / generation / family / DropChance before merging, so `text_en`/`name_en`
  and `text_tw`/`name_tw` are the same mod.

## Schema

```
meta: { source, retrieved, tier_definition, weight_definition, usage, class_keys }
classes: {
  <key>: {
    group, slug, name_en, name_tw, variant_tw, item_class_code, spawn_tags,
    source_tw, source_en, weights_available, counts, other_pools_on_page,
    families: [{
      gen: "prefix"|"suffix", family, families[], tags[],  // crafting tags
      max_tier, min_ilvl, top_ilvl,
      tiers: [{ tier, ilvl, weight, name_en, name_tw, text_en, text_tw, ranges[[lo,hi],...] }]
    }]
  }
}
```

- Tier: Tier 1 = highest-ilvl tier in the family (poe2db ModsView.js definition:
  rank of distinct Level values descending within generation+family).
  A tier can roll when item ilvl >= `tier.ilvl`.
- Weight: poe2db `DropChance` spawn weight. **weight == 1 means poe2db has no
  weight data** (its own UI excludes ≤1 from % calculation) — treat as unknown,
  never as a real weight of 1. `weights_available: false` classes have no weight
  data at all: `two_hand_swords`, all three jewels, `body_armours_str_dex_int`.
  A few families in otherwise-weighted classes are also weight-1-only
  (e.g. gloves `CriticalStrikeChanceIncrease`, rings `IncreasedCastSpeed`,
  belts `FlaskChargeGeneration`, int-armour `EnergyShieldRegeneration`).
  Crafting probabilities for those need another source or an explicit estimate.
- `ranges`: numeric (min—max) pairs parsed from `text_en` in order. Empty when
  the mod is a fixed value (e.g. `+2 to Level of all Melee Skills`, 246 tiers).
  Multi-stat mods join lines with ` / `.
- Same family = mutually exclusive. Some families hold several distinct mods at
  the same tier/ilvl (e.g. boots/body `ReducedAilmentDuration`: Shock/Chill/Freeze
  variants; amulets `IncreaseSocketedGemLevel`: 5 skill types;
  `body_armours_str_dex_int` `BaseLocalDefences`: armour/evasion/ES/combos) —
  these are separate rollable mods sharing one family, kept as separate tier rows.
- Jewels: poe2db lists every jewel mod at Level 1 with weight 1, i.e. no ilvl
  tiers and no weights — one tier per family (mostly). ilvl filtering is a no-op
  for jewels in this data.

## Coverage (32 classes, 819 families, 4,690 tier rows)

Armour classes are split by attribute variant because the pools differ
(defence types, attribute suffixes). Pick the variant matching the base item.

| key | 名稱 | prefix families | prefix tiers | suffix families | suffix tiers | weights |
|---|---|---:|---:|---:|---:|---|
| gloves_str | 手套(力) | 10 | 83 | 17 | 99 | yes |
| gloves_dex | 手套(敏) | 10 | 83 | 16 | 91 | yes |
| gloves_int | 手套(智) | 10 | 83 | 17 | 95 | yes |
| gloves_str_dex | 手套(力敏) | 10 | 80 | 18 | 104 | yes |
| gloves_str_int | 手套(力智) | 10 | 80 | 19 | 108 | yes |
| gloves_dex_int | 手套(敏智) | 10 | 80 | 18 | 100 | yes |
| helmets_str | 頭部(力) | 8 | 59 | 13 | 78 | yes |
| helmets_dex | 頭部(敏) | 8 | 59 | 13 | 78 | yes |
| helmets_int | 頭部(智) | 8 | 59 | 12 | 66 | yes |
| helmets_str_dex | 頭部(力敏) | 8 | 56 | 15 | 91 | yes |
| helmets_str_int | 頭部(力智) | 8 | 56 | 14 | 79 | yes |
| helmets_dex_int | 頭部(敏智) | 8 | 56 | 14 | 79 | yes |
| boots_str | 鞋子(力) | 6 | 44 | 11 | 85 | yes |
| boots_dex | 鞋子(敏) | 6 | 44 | 11 | 85 | yes |
| boots_int | 鞋子(智) | 6 | 44 | 11 | 81 | yes |
| boots_str_dex | 鞋子(力敏) | 6 | 41 | 13 | 98 | yes |
| boots_str_int | 鞋子(力智) | 6 | 41 | 13 | 94 | yes |
| boots_dex_int | 鞋子(敏智) | 6 | 41 | 13 | 94 | yes |
| body_armours_str | 胸甲(力) | 7 | 59 | 10 | 85 | yes |
| body_armours_dex | 胸甲(敏) | 7 | 59 | 10 | 85 | yes |
| body_armours_int | 胸甲(智) | 7 | 59 | 10 | 82 | yes |
| body_armours_str_dex | 胸甲(力敏) | 7 | 56 | 12 | 99 | yes |
| body_armours_str_int | 胸甲(力智) | 7 | 56 | 12 | 96 | yes |
| body_armours_dex_int | 胸甲(敏智) | 7 | 56 | 12 | 96 | yes |
| body_armours_str_dex_int | 胸甲(力敏智) | 5 | 93 | 14 | 110 | NO |
| belts | 腰帶 | 7 | 58 | 11 | 82 | yes |
| rings | 戒指 | 13 | 100 | 18 | 103 | yes |
| amulets | 項鍊 | 12 | 81 | 18 | 131 | yes |
| two_hand_swords | 雙手劍 | 8 | 70 | 19 | 91 | NO |
| jewel_ruby | 紅寶石 | 27 | 29 | 24 | 24 | NO |
| jewel_sapphire | 藍寶石 | 25 | 26 | 34 | 34 | NO |
| jewel_emerald | 綠寶石 | 33 | 34 | 41 | 42 | NO |
## Gaps / not included

- Only the `normal` pool. The same pages carry other pools (essence,
  perfect_essence, desecrated, corrupted, corruption_upgrade, bloodmark, bonded,
  Rune/SoulCore/Idol, breach_*, marksman/decay/soul/destruction/berserking/
  chronomancy, liquid for jewels, etc.) — counts per class are in
  `other_pools_on_page`, but the mods themselves are not in this file.
  Desecrated/essence crafting therefore needs a second extraction pass
  (same embedded JSON, different list key).
- No weights for two-hand swords / jewels / tri-attribute body armour (above).
- Other item classes not extracted (one-hand weapons, bows, shields, quivers,
  foci, sceptres, wands, staves, crossbows, quarterstaves, spears, flails,
  claws, daggers, talismans, Diamond/Time-Lost jewels, flasks, charms,
  waystones/tablets/relics) — same method works for all of them; slugs are
  listed on https://poe2db.tw/tw/Modifiers.
- One source quirk kept as-is: TC text for `ReducedAilmentDuration` (bleeding)
  shows a reversed range, e.g. `(60—56)%`; EN `(56—60)%` is what `ranges` uses.
- Data is a 2026-12-29 snapshot; re-extract after game patches. Rebuild method:
  curl each `https://poe2db.tw/{tw,us}/<Slug>` page, regex-extract the
  `new ModsView({...})` JSON, take `normal`, merge EN/TC positionally after
  asserting Level/gen/family/DropChance match, compute tier as above.
  robots.txt disallows only `/*/marked` and `/*/markdown_history`.
