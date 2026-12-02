using System;
using System.Collections.Generic;
using System.Reflection;
using Celeste;

namespace CustomSfxReplacer;

internal enum SfxCategory
{
    Movement,
    Interaction,
    UI,
    Misc,
}

/// <summary>一个可替换的「常见实体」：菜单里显示一个名字，对应一到多个原版 event 路径。</summary>
internal sealed class SfxSlot
{
    public SfxSlot(string id, SfxCategory category, string dialogKey, params string[] events)
    {
        Id = id;
        Category = category;
        DialogKey = dialogKey;
        Events = events ?? Array.Empty<string>();
    }

    /// <summary>带兜底显示名的槽位（自动补全的条目没有 Dialog key，用事件路径当名字）。</summary>
    public static SfxSlot WithFallbackLabel(
        string id, SfxCategory category, string dialogKey, string fallbackLabel, params string[] events)
    {
        return new SfxSlot(id, category, dialogKey, events)
        {
            FallbackLabel = fallbackLabel,
        };
    }

    public string Id { get; }

    public SfxCategory Category { get; }

    public string DialogKey { get; }

    public string FallbackLabel { get; private set; }

    public string[] Events { get; }

    /// <summary>「全部音效」里的二级分组 Dialog key；手工精选实体为 null。</summary>
    public string GroupKey { get; set; }

    public string GetDisplayName()
    {
        if (!string.IsNullOrEmpty(DialogKey) && Dialog.Has(DialogKey, Dialog.Language))
        {
            return Dialog.Clean(DialogKey, Dialog.Language);
        }
        return !string.IsNullOrEmpty(FallbackLabel) ? FallbackLabel : Id;
    }
}

/// <summary>
/// 预置的常见音效实体，按「移动 / 交互 / 界面 / 全部音效」四类分组。
/// 精选 41 条手工命名；其余 Celeste.SFX 里的一次性音效自动补进「全部音效」，
/// 并在其中按角色 / 通用 / 各章节 / 新内容 / 界面 / 其他再分一级。
/// </summary>
internal static class SfxSlots
{
    public static readonly (SfxCategory Category, string DialogKey)[] Categories =
    {
        (SfxCategory.Movement, "customsfxreplacer_cat_movement"),
        (SfxCategory.Interaction, "customsfxreplacer_cat_interaction"),
        (SfxCategory.UI, "customsfxreplacer_cat_ui"),
        (SfxCategory.Misc, "customsfxreplacer_cat_misc"),
    };

    /// <summary>「全部音效」的二级分组，顺序即菜单顺序。</summary>
    public static readonly (string Key, string DialogKey)[] MiscGroups =
    {
        ("grp_char", "customsfxreplacer_grp_char"),
        ("grp_general", "customsfxreplacer_grp_general"),
        ("grp_world_00", "customsfxreplacer_grp_world_00"),
        ("grp_world_01", "customsfxreplacer_grp_world_01"),
        ("grp_world_02", "customsfxreplacer_grp_world_02"),
        ("grp_world_03", "customsfxreplacer_grp_world_03"),
        ("grp_world_04", "customsfxreplacer_grp_world_04"),
        ("grp_world_05", "customsfxreplacer_grp_world_05"),
        ("grp_world_06", "customsfxreplacer_grp_world_06"),
        ("grp_world_07", "customsfxreplacer_grp_world_07"),
        ("grp_world_09", "customsfxreplacer_grp_world_09"),
        ("grp_new_content", "customsfxreplacer_grp_new_content"),
        ("grp_ui", "customsfxreplacer_grp_ui"),
        ("grp_other", "customsfxreplacer_grp_other"),
    };

    // 手工精选的 41 条（保持原样）
    private static readonly SfxSlot[] Curated =
    {
        // ---- 移动 ----
        new SfxSlot("jump", SfxCategory.Movement, "customsfxreplacer_slot_jump",
            "event:/char/madeline/jump"),
        new SfxSlot("wall_jump", SfxCategory.Movement, "customsfxreplacer_slot_wall_jump",
            "event:/char/madeline/jump_wall_left", "event:/char/madeline/jump_wall_right"),
        new SfxSlot("super_jump", SfxCategory.Movement, "customsfxreplacer_slot_super_jump",
            "event:/char/madeline/jump_super"),
        new SfxSlot("dash_red", SfxCategory.Movement, "customsfxreplacer_slot_dash_red",
            "event:/char/madeline/dash_red_left", "event:/char/madeline/dash_red_right"),
        new SfxSlot("dash_pink", SfxCategory.Movement, "customsfxreplacer_slot_dash_pink",
            "event:/char/madeline/dash_pink_left", "event:/char/madeline/dash_pink_right"),
        new SfxSlot("land", SfxCategory.Movement, "customsfxreplacer_slot_land",
            "event:/char/madeline/stand"),
        new SfxSlot("footstep", SfxCategory.Movement, "customsfxreplacer_slot_footstep",
            "event:/char/madeline/footstep"),
        new SfxSlot("wallslide", SfxCategory.Movement, "customsfxreplacer_slot_wallslide",
            "event:/char/madeline/wallslide"),
        new SfxSlot("grab", SfxCategory.Movement, "customsfxreplacer_slot_grab",
            "event:/char/madeline/grab"),
        new SfxSlot("grab_letgo", SfxCategory.Movement, "customsfxreplacer_slot_grab_letgo",
            "event:/char/madeline/grab_letgo"),
        new SfxSlot("death", SfxCategory.Movement, "customsfxreplacer_slot_death",
            "event:/char/madeline/death"),
        new SfxSlot("revive", SfxCategory.Movement, "customsfxreplacer_slot_revive",
            "event:/char/madeline/revive"),
        new SfxSlot("dreamblock_enter", SfxCategory.Movement, "customsfxreplacer_slot_dreamblock_enter",
            "event:/char/madeline/dreamblock_enter"),
        new SfxSlot("dreamblock_exit", SfxCategory.Movement, "customsfxreplacer_slot_dreamblock_exit",
            "event:/char/madeline/dreamblock_exit"),

        // ---- 交互 ----
        new SfxSlot("spring", SfxCategory.Interaction, "customsfxreplacer_slot_spring",
            "event:/game/general/spring"),
        new SfxSlot("strawberry", SfxCategory.Interaction, "customsfxreplacer_slot_strawberry",
            "event:/game/general/strawberry_touch"),
        new SfxSlot("gold_strawberry", SfxCategory.Interaction, "customsfxreplacer_slot_gold_strawberry",
            "event:/game/general/strawberry_blue_touch"),
        new SfxSlot("diamond", SfxCategory.Interaction, "customsfxreplacer_slot_diamond",
            "event:/game/general/diamond_touch"),
        new SfxSlot("switch", SfxCategory.Interaction, "customsfxreplacer_slot_switch",
            "event:/game/general/touchswitch_any"),
        new SfxSlot("switch_last", SfxCategory.Interaction, "customsfxreplacer_slot_switch_last",
            "event:/game/general/touchswitch_last_oneshot"),
        new SfxSlot("key", SfxCategory.Interaction, "customsfxreplacer_slot_key",
            "event:/game/general/key_get"),
        new SfxSlot("key_unlock", SfxCategory.Interaction, "customsfxreplacer_slot_key_unlock",
            "event:/game/03_resort/key_unlock"),
        new SfxSlot("cassette", SfxCategory.Interaction, "customsfxreplacer_slot_cassette",
            "event:/game/general/cassette_get"),
        new SfxSlot("booster_green", SfxCategory.Interaction, "customsfxreplacer_slot_booster_green",
            "event:/game/04_cliffside/greenbooster_enter"),
        new SfxSlot("booster_red", SfxCategory.Interaction, "customsfxreplacer_slot_booster_red",
            "event:/game/05_mirror_temple/redbooster_enter"),
        new SfxSlot("feather", SfxCategory.Interaction, "customsfxreplacer_slot_feather",
            "event:/game/06_reflection/feather_get"),
        new SfxSlot("bump_block", SfxCategory.Interaction, "customsfxreplacer_slot_bump_block",
            "event:/game/general/wall_break_stone", "event:/game/general/wall_break_wood",
            "event:/game/general/wall_break_ice"),

        // 凯文块（CrushBlock）：走 SoundSource，冲锋/回程是带 _loop 的实体循环音。
        new SfxSlot("kevin_activate", SfxCategory.Interaction, "customsfxreplacer_slot_kevin_activate",
            "event:/game/06_reflection/crushblock_activate"),
        new SfxSlot("kevin_move", SfxCategory.Interaction, "customsfxreplacer_slot_kevin_move",
            "event:/game/06_reflection/crushblock_move_loop",
            "event:/game/06_reflection/crushblock_move_loop_covert"),
        new SfxSlot("kevin_impact", SfxCategory.Interaction, "customsfxreplacer_slot_kevin_impact",
            "event:/game/06_reflection/crushblock_impact"),
        new SfxSlot("kevin_return", SfxCategory.Interaction, "customsfxreplacer_slot_kevin_return",
            "event:/game/06_reflection/crushblock_return_loop"),

        // ---- 界面 ----
        new SfxSlot("ui_select", SfxCategory.UI, "customsfxreplacer_slot_ui_select",
            "event:/ui/main/button_select"),
        new SfxSlot("ui_back", SfxCategory.UI, "customsfxreplacer_slot_ui_back",
            "event:/ui/main/button_back"),
        new SfxSlot("ui_rollover", SfxCategory.UI, "customsfxreplacer_slot_ui_rollover",
            "event:/ui/main/rollover_up", "event:/ui/main/rollover_down"),
        new SfxSlot("ui_pause", SfxCategory.UI, "customsfxreplacer_slot_ui_pause",
            "event:/ui/game/pause"),
        new SfxSlot("ui_unpause", SfxCategory.UI, "customsfxreplacer_slot_ui_unpause",
            "event:/ui/game/unpause"),

        // ---- 全部音效（精选的几条放「其他」）----
        new SfxSlot("heart_get", SfxCategory.Misc, "customsfxreplacer_slot_heart_get",
            "event:/game/general/crystalheart_bounce"),
        new SfxSlot("lookout", SfxCategory.Misc, "customsfxreplacer_slot_lookout",
            "event:/game/general/spotlight_intro"),
        new SfxSlot("fallblock", SfxCategory.Misc, "customsfxreplacer_slot_fallblock",
            "event:/game/general/fallblock_impact"),
    };

    public static readonly SfxSlot[] All;
    private static readonly Dictionary<string, SfxSlot> ByEvent;

    static SfxSlots()
    {
        var list = new List<SfxSlot>(Curated);
        var map = new Dictionary<string, SfxSlot>(StringComparer.OrdinalIgnoreCase);

        foreach (var slot in Curated)
        {
            foreach (var ev in slot.Events)
            {
                var norm = Normalize(ev);
                if (!string.IsNullOrEmpty(norm))
                {
                    map[norm] = slot;
                }
            }

            // 精选的杂项实体也归到「其他」组
            if (slot.Category == SfxCategory.Misc && string.IsNullOrEmpty(slot.GroupKey))
            {
                slot.GroupKey = "grp_other";
            }
        }

        // 反射 Celeste.SFX 里的所有事件常量，把没覆盖的一次性音效补进「全部音效」
        var extraEvents = new List<string>();
        foreach (var field in typeof(SFX).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType != typeof(string))
            {
                continue;
            }

            var raw = field.GetValue(null) as string;
            if (string.IsNullOrEmpty(raw) || !raw.StartsWith("event:/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ShouldSkipAutoEvent(raw))
            {
                continue;
            }

            var norm = Normalize(raw);
            if (string.IsNullOrEmpty(norm) || map.ContainsKey(norm))
            {
                continue;
            }

            extraEvents.Add(norm);
            map[norm] = null; // 占位防重
        }

        extraEvents.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var norm in extraEvents)
        {
            var id = "auto_" + norm.Replace('/', '_');
            var slot = SfxSlot.WithFallbackLabel(id, SfxCategory.Misc, null, norm, "event:/" + norm);
            slot.GroupKey = ComputeGroup(norm);
            list.Add(slot);
            map[norm] = slot;
        }

        All = list.ToArray();
        ByEvent = map;
    }

    private static bool ShouldSkipAutoEvent(string raw)
    {
        return raw.StartsWith("event:/music/", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("event:/env/", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("event:/new_content/music/", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("event:/new_content/env/", StringComparison.OrdinalIgnoreCase)
            || raw.IndexOf("ambience", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static string ComputeGroup(string norm)
    {
        if (norm.StartsWith("char/", StringComparison.OrdinalIgnoreCase))
        {
            return "grp_char";
        }

        if (norm.StartsWith("game/general/", StringComparison.OrdinalIgnoreCase))
        {
            return "grp_general";
        }

        if (norm.StartsWith("new_content/", StringComparison.OrdinalIgnoreCase))
        {
            return "grp_new_content";
        }

        if (norm.StartsWith("ui/", StringComparison.OrdinalIgnoreCase))
        {
            return "grp_ui";
        }

        if (norm.StartsWith("game/", StringComparison.OrdinalIgnoreCase))
        {
            var rest = norm.Substring("game/".Length);
            var slash = rest.IndexOf('/');
            if (slash > 0)
            {
                var chapter = rest.Substring(0, slash);
                switch (chapter)
                {
                    case "00_prologue": return "grp_world_00";
                    case "01_forsaken_city": return "grp_world_01";
                    case "02_old_site": return "grp_world_02";
                    case "03_resort": return "grp_world_03";
                    case "04_cliffside": return "grp_world_04";
                    case "05_mirror_temple": return "grp_world_05";
                    case "06_reflection": return "grp_world_06";
                    case "07_summit": return "grp_world_07";
                    case "09_core": return "grp_world_09";
                }
            }
        }

        return "grp_other";
    }

    public static SfxSlot Find(string eventPath)
    {
        var normalized = Normalize(eventPath);
        return normalized != null && ByEvent.TryGetValue(normalized, out var slot) ? slot : null;
    }

    internal static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var span = path.AsSpan().Trim();
        if (span.StartsWith("event:/", StringComparison.OrdinalIgnoreCase))
        {
            span = span.Slice(7);
        }
        else if (span.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
        {
            span = span.Slice(6).TrimStart('/');
        }

        span = span.Trim('/');
        if (span.Length == 0)
        {
            return null;
        }

        var str = span.ToString();
        return str.IndexOf('\\') >= 0 ? str.Replace('\\', '/') : str;
    }
}
