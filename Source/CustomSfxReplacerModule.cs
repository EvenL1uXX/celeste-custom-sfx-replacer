using System;
using Celeste.Mod;

namespace CustomSfxReplacer;

/// <summary>
/// 散装音效替换 Mod 的 Everest 入口。
/// 音效钩子、播放层、路径映射都交给 SfxReplacer；
/// 菜单条目由设置类上的 Create{属性名}Entry 方法生成。
/// </summary>
public sealed class CustomSfxReplacerModule : EverestModule
{
    public static CustomSfxReplacerModule Instance { get; private set; }

    public override Type SettingsType => typeof(CustomSfxSettings);

    /// <summary>当前设置实例（Everest 反序列化后即为 CustomSfxSettings）。</summary>
    public static CustomSfxSettings Settings => Instance?._Settings as CustomSfxSettings;

    /// <summary>供设置类生成菜单时访问播放层。</summary>
    internal SfxReplacer Replacer { get; private set; }

    public CustomSfxReplacerModule()
    {
        Instance = this;
    }

    public override void Load()
    {
        // 防御：少数时序下设置实例可能尚未由 Everest 创建。
        if (_Settings == null)
        {
            _Settings = new CustomSfxSettings();
        }

        // 探针每次启动默认关闭，需要时再在菜单里开或按快捷键切。
        if (_Settings is CustomSfxSettings settings)
        {
            settings.SfxProbe = false;
        }

        Replacer = new SfxReplacer(this);
        Replacer.Load();
        Logger.Log(LogLevel.Info, "CustomSfxReplacer", "音效替换已就绪。");
    }

    public override void Unload()
    {
        Replacer?.Unload();
        Replacer = null;
        Logger.Log(LogLevel.Info, "CustomSfxReplacer", "音效替换已卸载。");
    }
}
