using System;
using System.Collections.Generic;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;

namespace CustomSfxReplacer;

/// <summary>
/// 本 Mod 的游戏内设置。Everest 会按公开属性自动生成菜单项；
/// 自定义条目用的是「设置类上的 Create{属性名}Entry 方法」这个约定。
/// </summary>
public sealed class CustomSfxSettings : EverestModuleSettings
{
    private readonly List<Action> slotLabelRefreshers = new List<Action>();

    [SettingName("customsfxreplacer_enabled")]
    public bool Enabled { get; set; } = true;

    [SettingName("customsfxreplacer_sfxprobe")]
    public bool SfxProbe { get; set; } = false;

    [SettingName("customsfxreplacer_previewkey")]
    public ButtonBinding PreviewKey { get; set; } = new ButtonBinding();

    [SettingName("customsfxreplacer_probekey")]
    public ButtonBinding ProbeKey { get; set; } = new ButtonBinding();

    [SettingName("customsfxreplacer_slots")]
    public string Slots
    {
        get => string.Empty;
        set { }
    }

    [SettingName("customsfxreplacer_activepack")]
    public string ActivePack { get; set; } = "Default";

    [SettingName("customsfxreplacer_reloadaudio")]
    public string ReloadAudio
    {
        get => string.Empty;
        set { }
    }

    /// <summary>实体行：确认键选文件，左键恢复原版、右键切回自定义。</summary>
    internal sealed class SlotButton : TextMenu.Button
    {
        public Action OnOriginal;
        public Action OnRestore;

        public SfxSlot Slot { get; }

        public SlotButton(string label, SfxSlot slot) : base(label)
        {
            Slot = slot;
        }

        public override void LeftPressed()
        {
            OnOriginal?.Invoke();
        }

        public override void RightPressed()
        {
            OnRestore?.Invoke();
        }

        // ---- 高亮行跟踪 + 「已替换」配色 ----

        private static SfxSlot lastHighlighted;
        private static DateTime lastHighlightedTime;

        private static readonly Color BoundColor = new Color(1f, 0.84f, 0.4f);

        public override void Render(Vector2 position, bool highlighted)
        {
            if (highlighted)
            {
                if (Slot != null)
                {
                    lastHighlighted = Slot;
                    lastHighlightedTime = DateTime.UtcNow;
                }

                base.Render(position, highlighted);
                return;
            }

            // 有生效绑定的行换个颜色，一眼看出哪些被替换过；选中时仍用游戏自己的高亮色。
            if (Slot != null && Replacer?.HasBinding(Slot) == true)
            {
                DrawBoundLabel(position);
                return;
            }

            base.Render(position, highlighted);
        }

        /// <summary>照搬 Celeste 的 Button.Render，只把文字颜色换成「已替换」色。</summary>
        private void DrawBoundLabel(Vector2 position)
        {
            if (Container == null)
            {
                return;
            }

            var alpha = Container.Alpha;
            var color = BoundColor * alpha;
            var outline = Color.Black * alpha * alpha * alpha;

            // 与原版一致：TwoColumn 且非 AlwaysCenter 是左对齐（不偏移、justify 0），
            // 其余情况居中（右移半宽、justify 0.5）。
            var leftAligned = Container.InnerContent == TextMenu.InnerContentMode.TwoColumn && !AlwaysCenter;
            var pos = position + (leftAligned ? Vector2.Zero : new Vector2(Container.Width * 0.5f, 0f));
            var justify = new Vector2(leftAligned ? 0f : 0.5f, 0.5f);
            ActiveFont.DrawOutline(Label, pos, justify, Vector2.One, color, 2f, outline);
        }

        public static SfxSlot GetHighlightedSlot()
        {
            if (lastHighlighted == null)
            {
                return null;
            }

            return (DateTime.UtcNow - lastHighlightedTime).TotalMilliseconds > 200 ? null : lastHighlighted;
        }
    }

    /// <summary>「移动 / 交互 / 界面」+「全部音效」各目录，全部平铺成顶层子菜单（避免嵌套子菜单不可选）。</summary>
    public void CreateSlotsEntry(TextMenu menu, bool inGame)
    {
        slotLabelRefreshers.Clear();

        foreach (var (category, categoryDialogKey) in SfxSlots.Categories)
        {
            if (category == SfxCategory.Misc)
            {
                continue;
            }

            var capturedCategory = category;
            var subMenu = new TextMenuExt.SubMenu(Dialog.Clean(categoryDialogKey, Dialog.Language), false);
            if (AddSlotItems(subMenu, slot => slot.Category == capturedCategory) > 0)
            {
                menu.Add(subMenu);
            }
        }

        // 「全部音效」按目录拆成顶层子菜单：角色 / 通用 / 各章节 / 新内容 / 界面 / 其他。
        foreach (var (groupKey, groupDialogKey) in SfxSlots.MiscGroups)
        {
            var capturedGroup = groupKey;
            var subMenu = new TextMenuExt.SubMenu(Dialog.Clean(groupDialogKey, Dialog.Language), false);
            if (AddSlotItems(subMenu, slot => slot.Category == SfxCategory.Misc && slot.GroupKey == capturedGroup) > 0)
            {
                menu.Add(subMenu);
            }
        }
    }

    private int AddSlotItems(TextMenuExt.SubMenu target, Func<SfxSlot, bool> match)
    {
        var added = 0;
        foreach (var slot in SfxSlots.All)
        {
            if (!match(slot))
            {
                continue;
            }

            var captured = slot;
            var item = new SlotButton(SlotLabel(captured), captured);

            // 按确认键（G）永远弹文件选择框；取消或失败时恢复原标签，不在菜单里留下死提示。
            item.Pressed(() =>
            {
                var replacer = Replacer;
                if (replacer == null)
                {
                    return;
                }

                var picked = FileDialog.PickAudioFile();
                if (string.IsNullOrEmpty(picked))
                {
                    Audio.Play(SFX.ui_main_button_back);
                    item.Label = SlotLabel(captured);
                    return;
                }

                var dest = replacer.ImportFile(picked);
                if (dest == null)
                {
                    Audio.Play(SFX.ui_main_button_invalid);
                    item.Label = SlotLabel(captured);
                    return;
                }

                replacer.BindSlot(captured.Id, dest);
                item.Label = SlotLabel(captured);
                replacer.PreviewSlot(captured.Id);
            });

            // 左键：恢复原版（不删文件，先收起来）；右键：切回刚才收起来的那个文件。
            item.OnOriginal = () =>
            {
                var replacer = Replacer;
                if (replacer != null && replacer.DisableSlot(captured))
                {
                    item.Label = SlotLabel(captured);
                    Audio.Play(SFX.ui_main_button_back);
                }
                else
                {
                    Audio.Play(SFX.ui_main_button_invalid);
                }
            };

            item.OnRestore = () =>
            {
                var replacer = Replacer;
                if (replacer != null && replacer.EnableSlot(captured))
                {
                    item.Label = SlotLabel(captured);
                    Audio.Play(SFX.ui_main_button_select);
                }
                else
                {
                    Audio.Play(SFX.ui_main_button_invalid);
                }
            };

            target.Add(item);
            added++;
            slotLabelRefreshers.Add(() => item.Label = SlotLabel(captured));
        }

        return added;
    }

    /// <summary>循环切换当前音效包；只有一个包时给出明确提示。</summary>
    public void CreateActivePackEntry(TextMenu menu, bool inGame)
    {
        var item = new TextMenu.Button(ActivePackLabel());
        item.Pressed(() =>
        {
            var replacer = Replacer;
            if (replacer == null)
            {
                return;
            }

            var packs = replacer.ListPacks();
            if (packs.Count <= 1)
            {
                Audio.Play(SFX.ui_main_button_invalid);
                item.Label = ActivePackLabel() + " ("
                    + Dialog.Clean("customsfxreplacer_only_one_pack", Dialog.Language) + ")";
                return;
            }

            replacer.CyclePack();
            Audio.Play(SFX.ui_main_button_select);
            item.Label = ActivePackLabel();
        });
        item.OnLeave = () => item.Label = ActivePackLabel();
        menu.Add(item);
    }

    /// <summary>清空全部替换：删导入副本、清绑定，一切回原版。</summary>
    public void CreateReloadAudioEntry(TextMenu menu, bool inGame)
    {
        var baseLabel = Dialog.Clean("customsfxreplacer_reloadaudio", Dialog.Language);
        var item = new TextMenu.Button(baseLabel);
        item.Pressed(() =>
        {
            Replacer?.ResetAll();
            RefreshSlotLabels();
            Audio.Play(SFX.ui_main_button_select);
            item.Label = Dialog.Clean("customsfxreplacer_reloadaudio_done", Dialog.Language)
                + " (" + (Replacer?.BoundCount ?? 0) + ")";
        });
        item.OnLeave = () => item.Label = baseLabel;
        menu.Add(item);
    }

    private static SfxReplacer Replacer => CustomSfxReplacerModule.Instance?.Replacer;

    private void RefreshSlotLabels()
    {
        foreach (var refresh in slotLabelRefreshers)
        {
            refresh();
        }
    }

    private string SlotLabel(SfxSlot slot)
    {
        var name = slot.GetDisplayName();
        var file = Replacer?.GetBindingFileName(slot);
        var shown = string.IsNullOrEmpty(file)
            ? Dialog.Clean("customsfxreplacer_original", Dialog.Language)
            : file;
        return name + "：" + shown;
    }

    private string ActivePackLabel()
    {
        var pack = Replacer?.CurrentPack ?? "Default";
        return Dialog.Clean("customsfxreplacer_activepack", Dialog.Language) + ": " + pack;
    }
}
