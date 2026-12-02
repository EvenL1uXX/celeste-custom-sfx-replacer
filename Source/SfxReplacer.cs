using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Celeste;
using Celeste.Mod;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace CustomSfxReplacer;

/// <summary>
/// 拦截 Celeste 的一次性音效触发，命中「实体绑定」时播放导入的散装音频，
/// 未命中则透传原版。保留旧的按路径映射作为兜底。
/// 热路径（Audio.Play 钩子）只做内存查表，不碰磁盘。
/// </summary>
internal sealed class SfxReplacer
{
    private const string Tag = "CustomSfxReplacer";
    private const double ProbeFadeSeconds = 6.0;
    private const int ProbeMaxLines = 6;
    private const int ProbeMaxEntries = 64;

    // 试听实例的兜底时长：_loop 类事件自己不会停，超过这个时间强收，避免总线一直被占用。
    private const double PreviewMaxSeconds = 2.5;

    private static readonly string[] AudioExtensions = { ".wav", ".ogg", ".mp3" };

    // 环境风声/章节氛围音挂在 bus:/gameplay_sfx/ambience，试听时单独冻住它。
    private const string AmbienceBus = "bus:/gameplay_sfx/ambience";

    private readonly CustomSfxReplacerModule module;

    // 旧机制：事件路径（相对、无扩展名）→ 具体文件
    private readonly Dictionary<string, string> fileMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // 旧机制：目录路径 → 目录内音频文件
    private readonly Dictionary<string, List<string>> folderMap =
        new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

    // 新机制：实体 id → 导入文件（相对 mod 根目录）
    private readonly Dictionary<string, string> bindings =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // 已解析成绝对路径、且确认存在的绑定（热路径只查这个）
    private readonly Dictionary<string, string> resolvedBindings =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // 被「恢复原版」按下后暂时停用的绑定（slot → 文件名），按右键可以原样切回来。
    private readonly Dictionary<string, string> disabledBindings =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> resolvedDisabledBindings =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // 探针日志节流：路径 → 上次写日志的场景时间
    private readonly Dictionary<string, double> lastProbeLogTime =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

    // 导入目录里的音频文件（绝对路径，按名字排序）
    private readonly List<string> importFiles = new List<string>();

    // 已加载的 FMOD.Sound，按文件路径缓存
    private readonly Dictionary<string, FMOD.Sound> soundCache =
        new Dictionary<string, FMOD.Sound>(StringComparer.OrdinalIgnoreCase);

    private readonly List<FMOD.Channel> activeChannels = new List<FMOD.Channel>();

    // 所有经过我们的钩子、由游戏自己播的原版实例（Audio.Play 返回值 + SoundSource.instance），
    // 用于试听时逐个冻结，避免解冻总线把暂停前的声音一起放出来。
    private readonly List<FMOD.Studio.EventInstance> trackedInstances =
        new List<FMOD.Studio.EventInstance>();
    private readonly List<FMOD.Studio.EventInstance> pausedForPreview =
        new List<FMOD.Studio.EventInstance>();

    private static readonly FieldInfo SoundSourceInstanceField =
        typeof(SoundSource).GetField("instance", BindingFlags.Instance | BindingFlags.NonPublic);

    // SoundSource 驱动的实体循环音（凯文块冲锋、回程等）→ 我们自己的通道，跟着实体起停。
    private readonly Dictionary<SoundSource, FMOD.Channel> activeSourceChannels =
        new Dictionary<SoundSource, FMOD.Channel>();

    private readonly List<ProbeEntry> probe = new List<ProbeEntry>();
    private readonly Random random = new Random();

    private readonly string[] probeLines = new string[ProbeMaxLines];
    private readonly float[] probeAlphas = new float[ProbeMaxLines];

    private bool hooked;

    private bool bypassOverride;
    private bool previewKeyDown;
    private bool probeKeyDown;

    private FMOD.Studio.EventInstance activePreviewInstance;
    private FMOD.Channel activePreviewChannel;
    private bool previewUnpausedGameplayBus;
    private bool previewPausedAmbienceBus;
    private bool previewPausedOtherInstances;
    private DateTime previewStartUtc;

    private struct ProbeEntry
    {
        public string Path;
        public double Time;
    }

    public SfxReplacer(CustomSfxReplacerModule module)
    {
        this.module = module;
    }

    private static CustomSfxSettings Settings => CustomSfxReplacerModule.Settings;

    public string CurrentPack
    {
        get
        {
            var pack = Settings?.ActivePack;
            return string.IsNullOrWhiteSpace(pack) ? "Default" : pack.Trim();
        }
    }

    public string ModRoot => module?.Metadata?.PathDirectory;

    public string ImportDir => string.IsNullOrEmpty(ModRoot) ? null : Path.Combine(ModRoot, "CustomSFX", "Import");

    private string BindingsPath => string.IsNullOrEmpty(ModRoot) ? null : Path.Combine(ModRoot, "CustomSFX", "bindings.json");

    private string DisabledBindingsPath => string.IsNullOrEmpty(ModRoot) ? null : Path.Combine(ModRoot, "CustomSFX", "bindings_off.json");

    private string PackRoot
    {
        get
        {
            var root = ModRoot;
            return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "CustomSFX", CurrentPack);
        }
    }

    // ---------------------------------------------------------------------
    // 生命周期
    // ---------------------------------------------------------------------

    public void Load()
    {
        LoadBindings();
        RefreshImports();
        Reload();
        Hook();
    }

    public void Unload()
    {
        Unhook();
        StopPreviewInstance(restorePause: true);
        StopAllChannels();
        ReleaseSounds();
        trackedInstances.Clear();
        pausedForPreview.Clear();
        probe.Clear();
        lastProbeLogTime.Clear();
    }

    /// <summary>释放全部 Sound 句柄并重新扫描当前音效包（菜单里的 Reload Audio）。</summary>
    public void Reload()
    {
        StopAllChannels();
        ReleaseSounds();
        LoadBindings();
        RefreshImports();
        fileMap.Clear();
        folderMap.Clear();
        Scan();
        RebuildResolvedBindings();
    }

    /// <summary>
    /// 「清空全部」：删掉导入目录里的音频副本、清空全部绑定（含被收起的），一切回到原版。
    /// </summary>
    public void ResetAll()
    {
        StopAllChannels();
        StopPreviewInstance(restorePause: true);
        ReleaseSounds();

        bindings.Clear();
        disabledBindings.Clear();
        SaveBindings();
        SaveDisabledBindings();

        var dir = ImportDir;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            try
            {
                foreach (var file in Directory.GetFiles(dir))
                {
                    if (!IsAudioFile(file))
                    {
                        continue;
                    }

                    // 单个文件被占用时只跳过它，别让整轮清理中断。
                    try
                    {
                        File.Delete(file);
                    }
                    catch (Exception e)
                    {
                        Logger.Log(LogLevel.Warn, Tag, "删除导入文件失败 '" + file + "'：" + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log(LogLevel.Warn, Tag, "清空导入目录出错：" + e.Message);
            }
        }

        RefreshImports();
        RebuildResolvedBindings();
        Logger.Log(LogLevel.Info, Tag, "已清空全部导入与绑定，恢复原版。");
    }

    /// <summary>循环切换到下一个音效包。</summary>
    public void CyclePack()
    {
        var packs = ListPacks();
        if (packs.Count == 0 || Settings == null)
        {
            return;
        }

        var current = CurrentPack;
        var index = packs.FindIndex(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase));
        index = index < 0 ? 0 : (index + 1) % packs.Count;

        Settings.ActivePack = packs[index];
        Reload();
        Logger.Log(LogLevel.Info, Tag, "已切换音效包：" + Settings.ActivePack);
    }

    public List<string> ListPacks()
    {
        var result = new List<string>();
        var root = ModRoot;
        if (string.IsNullOrEmpty(root))
        {
            result.Add("Default");
            return result;
        }

        var dir = Path.Combine(root, "CustomSFX");
        if (Directory.Exists(dir))
        {
            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, "Import", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(name);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log(LogLevel.Warn, Tag, "扫描音效包列表出错：" + e.Message);
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        if (result.Count == 0)
        {
            result.Add("Default");
        }
        return result;
    }

    // ---------------------------------------------------------------------
    // 实体绑定与导入
    // ---------------------------------------------------------------------

    /// <summary>重新扫描 CustomSFX/Import 里的音频文件。</summary>
    public void RefreshImports()
    {
        importFiles.Clear();
        var dir = ImportDir;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            try
            {
                foreach (var file in Directory.GetFiles(dir))
                {
                    if (IsAudioFile(file))
                    {
                        importFiles.Add(file);
                    }
                }
                importFiles.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                Logger.Log(LogLevel.Warn, Tag, "扫描导入目录出错：" + e.Message);
            }
        }

        RebuildResolvedBindings();
    }

    public int ImportFileCount => importFiles.Count;

    /// <summary>把外部音频文件复制进 Import 目录，返回目标路径；失败返回 null。</summary>
    public string ImportFile(string sourcePath)
    {
        var dir = ImportDir;
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(dir);
            var name = Path.GetFileName(sourcePath);
            var dest = Path.Combine(dir, name);
            var n = 1;
            while (File.Exists(dest))
            {
                dest = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + "_" + (++n) + Path.GetExtension(name));
            }

            File.Copy(sourcePath, dest);
            RefreshImports();
            Logger.Log(LogLevel.Info, Tag, "已导入：" + Path.GetFileName(dest));
            return dest;
        }
        catch (Exception e)
        {
            Logger.Log(LogLevel.Warn, Tag, "导入文件出错：" + e.Message);
            return null;
        }
    }

    /// <summary>返回某实体当前绑定的文件名；未绑定或文件不存在时返回 null（与实际播放一致）。</summary>
    public string GetBindingFileName(string slotId)
    {
        if (resolvedBindings.TryGetValue(slotId, out var file) && !string.IsNullOrEmpty(file))
        {
            return Path.GetFileName(file);
        }
        return null;
    }

    /// <summary>按槽位取绑定文件名，兼容旧版记在 auto_ 条目上的绑定。</summary>
    public string GetBindingFileName(SfxSlot slot)
    {
        return slot != null && ResolveBindingFile(slot, out var file) ? Path.GetFileName(file) : null;
    }

    /// <summary>当前已绑定实体数量。</summary>
    public int BoundCount => resolvedBindings.Count;

    public bool HasBinding(string slotId) => !string.IsNullOrEmpty(slotId) && resolvedBindings.ContainsKey(slotId);

    public bool HasBinding(SfxSlot slot) => slot != null && ResolveBindingFile(slot, out _);

    /// <summary>
    /// 旧版本里精选槽位的 Events 是空的（构造函数重载踩坑），那时用户在「全部音效」里绑定的 id 是
    /// auto_&lt;event 路径&gt;。事件现在归精选槽位，这里回退查一次旧 id，避免既有绑定静默失效。
    /// </summary>
    private bool ResolveBindingFile(SfxSlot slot, out string file)
    {
        file = null;
        if (slot == null)
        {
            return false;
        }

        if (resolvedBindings.TryGetValue(slot.Id, out file) && !string.IsNullOrEmpty(file))
        {
            return true;
        }

        var legacy = LegacySlotId(slot);
        return legacy != null
            && resolvedBindings.TryGetValue(legacy, out file)
            && !string.IsNullOrEmpty(file);
    }

    private static string LegacySlotId(SfxSlot slot)
    {
        if (slot == null || slot.Events == null || slot.Events.Length == 0)
        {
            return null;
        }

        var norm = SfxSlots.Normalize(slot.Events[0]);
        return string.IsNullOrEmpty(norm) ? null : "auto_" + norm.Replace('/', '_');
    }

    public void UnbindSlot(string slotId)
    {
        if (string.IsNullOrEmpty(slotId))
        {
            return;
        }

        if (bindings.Remove(slotId))
        {
            SaveBindings();
            RebuildResolvedBindings();
        }
    }

    /// <summary>按槽位解除绑定，连同旧版的 auto_ id 一起清掉。</summary>
    public void UnbindSlot(SfxSlot slot)
    {
        if (slot == null)
        {
            return;
        }

        var changed = bindings.Remove(slot.Id);
        var legacy = LegacySlotId(slot);
        if (legacy != null && bindings.Remove(legacy))
        {
            changed = true;
        }

        if (changed)
        {
            SaveBindings();
            RebuildResolvedBindings();
        }
    }

    /// <summary>
    /// 左键：暂时恢复原版。绑定文件不删，挪进 disabled 表，右键可以原样切回来。
    /// 返回 false 表示这个槽位本来就没绑定（播放「无效」提示音）。
    /// </summary>
    public bool DisableSlot(SfxSlot slot)
    {
        if (slot == null)
        {
            return false;
        }

        string rel = null;
        if (!bindings.TryGetValue(slot.Id, out rel))
        {
            var legacy = LegacySlotId(slot);
            if (legacy != null)
            {
                bindings.TryGetValue(legacy, out rel);
            }
        }

        if (string.IsNullOrWhiteSpace(rel))
        {
            return false;
        }

        bindings.Remove(slot.Id);
        var legacyId = LegacySlotId(slot);
        if (legacyId != null)
        {
            bindings.Remove(legacyId);
        }

        disabledBindings[slot.Id] = rel;
        SaveBindings();
        SaveDisabledBindings();
        RebuildResolvedBindings();
        Logger.Log(LogLevel.Info, Tag, "已恢复原版（可右键切回）：" + slot.Id);
        return true;
    }

    /// <summary>右键：把上次「恢复原版」收起来的文件重新绑上。</summary>
    public bool EnableSlot(SfxSlot slot)
    {
        // resolvedDisabledBindings 只装「文件仍存在」的条目：文件被外部删掉时按右键不该假装成功。
        if (slot == null
            || !resolvedDisabledBindings.ContainsKey(slot.Id)
            || !disabledBindings.TryGetValue(slot.Id, out var rel)
            || string.IsNullOrWhiteSpace(rel))
        {
            return false;
        }

        bindings[slot.Id] = rel;
        disabledBindings.Remove(slot.Id);
        SaveBindings();
        SaveDisabledBindings();
        RebuildResolvedBindings();
        Logger.Log(LogLevel.Info, Tag, "已切回自定义音效：" + slot.Id);
        return true;
    }

    /// <summary>被停用的文件名（菜单里显示「原版 → xxx」用）。</summary>
    public string GetDisabledFileName(SfxSlot slot)
    {
        return slot != null
            && resolvedDisabledBindings.TryGetValue(slot.Id, out var file)
            && !string.IsNullOrEmpty(file)
            ? Path.GetFileName(file)
            : null;
    }

    /// <summary>直接把某个实体绑定到指定文件（导入后立即分配用）。</summary>
    public void BindSlot(string slotId, string absolutePath)
    {
        if (string.IsNullOrEmpty(slotId) || string.IsNullOrEmpty(absolutePath))
        {
            return;
        }

        bindings[slotId] = ToRelative(absolutePath);
        disabledBindings.Remove(slotId);
        SaveBindings();
        SaveDisabledBindings();
        RebuildResolvedBindings();
    }

    /// <summary>试听当前实际会听到的声音：有生效绑定就播自定义文件，否则播原版。</summary>
    public void PreviewActive(SfxSlot slot)
    {
        if (slot == null)
        {
            return;
        }

        if (ResolveBindingFile(slot, out var file))
        {
            Logger.Log(LogLevel.Info, Tag, "试听自定义：" + Path.GetFileName(file));
            StopPreviewInstance(restorePause: true);
            PlayPreviewFile(file);
            return;
        }

        PreviewOriginal(slot);
    }

    /// <summary>试听某实体当前绑定的文件。</summary>
    public void PreviewSlot(string slotId)
    {
        if (resolvedBindings.TryGetValue(slotId, out var file))
        {
            PlayFile(file);
        }
    }

    /// <summary>在「原版 + 导入文件」之间循环切换某实体的绑定，返回新的显示名。</summary>
    public string CycleBinding(string slotId)
    {
        var candidates = new List<string> { null };
        foreach (var file in importFiles)
        {
            candidates.Add(ToRelative(file));
        }

        var current = bindings.TryGetValue(slotId, out var rel) ? rel : null;
        var index = candidates.FindIndex(c => string.Equals(c, current, StringComparison.OrdinalIgnoreCase));
        index = index < 0 ? 0 : (index + 1) % candidates.Count;

        if (candidates[index] == null)
        {
            bindings.Remove(slotId);
        }
        else
        {
            bindings[slotId] = candidates[index];
        }

        SaveBindings();
        RebuildResolvedBindings();
        return GetBindingFileName(slotId);
    }

    private string ToRelative(string absolutePath)
    {
        var root = ModRoot;
        if (string.IsNullOrEmpty(root))
        {
            return absolutePath;
        }
        return Path.GetRelativePath(root, absolutePath).Replace('\\', '/');
    }

    private void LoadBindings()
    {
        bindings.Clear();
        var path = BindingsPath;
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (data != null)
                {
                    foreach (var kv in data)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Value))
                        {
                            bindings[kv.Key] = kv.Value;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log(LogLevel.Warn, Tag, "读取绑定配置出错：" + e.Message);
            }
        }

        LoadDisabledBindings();
        RebuildResolvedBindings();
    }

    private void SaveBindings()
    {
        var path = BindingsPath;
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(bindings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e)
        {
            Logger.Log(LogLevel.Warn, Tag, "保存绑定配置出错：" + e.Message);
        }
    }

    private void LoadDisabledBindings()
    {
        disabledBindings.Clear();
        var path = DisabledBindingsPath;
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
        {
            try
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (data != null)
                {
                    foreach (var kv in data)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Value))
                        {
                            disabledBindings[kv.Key] = kv.Value;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Log(LogLevel.Warn, Tag, "读取停用绑定出错：" + e.Message);
            }
        }
    }

    private void SaveDisabledBindings()
    {
        var path = DisabledBindingsPath;
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(disabledBindings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e)
        {
            Logger.Log(LogLevel.Warn, Tag, "保存停用绑定出错：" + e.Message);
        }
    }

    /// <summary>把相对路径绑定解析成绝对路径并检查存在性；只在加载/改绑/重载时调用。</summary>
    private void RebuildResolvedBindings()
    {
        resolvedBindings.Clear();
        resolvedDisabledBindings.Clear();
        ResolveInto(bindings, resolvedBindings, "绑定的文件不存在，已忽略：");
        ResolveInto(disabledBindings, resolvedDisabledBindings, "停用的文件不存在，已忽略：");
    }

    private void ResolveInto(
        Dictionary<string, string> source, Dictionary<string, string> target, string warnPrefix)
    {
        var root = ModRoot;
        foreach (var kv in source)
        {
            if (string.IsNullOrWhiteSpace(kv.Value))
            {
                continue;
            }

            var rel = kv.Value.Replace('/', Path.DirectorySeparatorChar);
            var full = string.IsNullOrEmpty(root) ? rel : Path.Combine(root, rel);
            try
            {
                full = Path.GetFullPath(full);
            }
            catch
            {
                // 路径异常时保留原样，后续 File.Exists 会判否。
            }

            if (File.Exists(full))
            {
                target[kv.Key] = full;
            }
            else
            {
                Logger.Log(LogLevel.Warn, Tag, warnPrefix + full);
            }
        }
    }

    // ---------------------------------------------------------------------
    // 钩子
    // ---------------------------------------------------------------------

    private void Hook()
    {
        if (hooked)
        {
            return;
        }
        hooked = true;

        On.Celeste.Audio.Play_string += OnPlayString;
        On.Celeste.Audio.Play_string_string_float += OnPlayStringParam;
        On.Celeste.Audio.Play_string_Vector2 += OnPlayPosition;
        On.Celeste.Audio.Play_string_Vector2_string_float += OnPlayPositionParam;
        On.Celeste.Audio.Play_string_Vector2_string_float_string_float += OnPlayPositionParam2;
        On.Celeste.Audio.CreateInstance += OnCreateInstance;
        On.Celeste.Audio.Loop_string += OnLoopString;
        On.Celeste.Audio.Loop_string_string_float += OnLoopStringParam;
        On.Celeste.Audio.Loop_string_Vector2 += OnLoopPosition;
        On.Celeste.Audio.Loop_string_Vector2_string_float += OnLoopPositionParam;
        On.Celeste.SoundSource.Play += OnSoundSourcePlay;
        On.Celeste.SoundSource.Stop += OnSoundSourceStop;
        On.Celeste.SoundSource.Removed += OnSoundSourceRemoved;
        On.Celeste.SoundSource.EntityRemoved += OnSoundSourceEntityRemoved;
        On.Celeste.SoundSource.SceneEnd += OnSoundSourceSceneEnd;
        On.Celeste.Audio.Update += OnAudioUpdate;
        On.Celeste.Level.AfterRender += OnLevelAfterRender;
    }

    private void Unhook()
    {
        if (!hooked)
        {
            return;
        }
        hooked = false;

        On.Celeste.Audio.Play_string -= OnPlayString;
        On.Celeste.Audio.Play_string_string_float -= OnPlayStringParam;
        On.Celeste.Audio.Play_string_Vector2 -= OnPlayPosition;
        On.Celeste.Audio.Play_string_Vector2_string_float -= OnPlayPositionParam;
        On.Celeste.Audio.Play_string_Vector2_string_float_string_float -= OnPlayPositionParam2;
        On.Celeste.Audio.CreateInstance -= OnCreateInstance;
        On.Celeste.Audio.Loop_string -= OnLoopString;
        On.Celeste.Audio.Loop_string_string_float -= OnLoopStringParam;
        On.Celeste.Audio.Loop_string_Vector2 -= OnLoopPosition;
        On.Celeste.Audio.Loop_string_Vector2_string_float -= OnLoopPositionParam;
        On.Celeste.SoundSource.Play -= OnSoundSourcePlay;
        On.Celeste.SoundSource.Stop -= OnSoundSourceStop;
        On.Celeste.SoundSource.Removed -= OnSoundSourceRemoved;
        On.Celeste.SoundSource.EntityRemoved -= OnSoundSourceEntityRemoved;
        On.Celeste.SoundSource.SceneEnd -= OnSoundSourceSceneEnd;
        On.Celeste.Audio.Update -= OnAudioUpdate;
        On.Celeste.Level.AfterRender -= OnLevelAfterRender;
    }

    private FMOD.Studio.EventInstance OnPlayString(On.Celeste.Audio.orig_Play_string orig, string path)
    {
        if (TryPlay(path))
        {
            return null;
        }

        var instance = orig(path);
        TrackInstance(instance);
        return instance;
    }

    private FMOD.Studio.EventInstance OnPlayStringParam(
        On.Celeste.Audio.orig_Play_string_string_float orig, string path, string param, float value)
    {
        if (TryPlay(path))
        {
            return null;
        }

        var instance = orig(path, param, value);
        TrackInstance(instance);
        return instance;
    }

    private FMOD.Studio.EventInstance OnPlayPosition(
        On.Celeste.Audio.orig_Play_string_Vector2 orig, string path, Vector2 position)
    {
        if (TryPlay(path))
        {
            return null;
        }

        var instance = orig(path, position);
        TrackInstance(instance);
        return instance;
    }

    private FMOD.Studio.EventInstance OnPlayPositionParam(
        On.Celeste.Audio.orig_Play_string_Vector2_string_float orig,
        string path, Vector2 position, string param, float value)
    {
        if (TryPlay(path))
        {
            return null;
        }

        var instance = orig(path, position, param, value);
        TrackInstance(instance);
        return instance;
    }

    private FMOD.Studio.EventInstance OnPlayPositionParam2(
        On.Celeste.Audio.orig_Play_string_Vector2_string_float_string_float orig,
        string path, Vector2 position, string param, float value, string param2, float value2)
    {
        if (TryPlay(path))
        {
            return null;
        }

        var instance = orig(path, position, param, value, param2, value2);
        TrackInstance(instance);
        return instance;
    }

    // ---- CreateInstance / Loop：环境音、氛围音和长循环从这里进，不进 Audio.Play ----

    private FMOD.Studio.EventInstance OnCreateInstance(
        On.Celeste.Audio.orig_CreateInstance orig, string path, Vector2? position)
    {
        var instance = orig(path, position);
        if (!IsMusicPath(path))
        {
            TrackInstance(instance);
        }
        return instance;
    }

    private FMOD.Studio.EventInstance OnLoopString(On.Celeste.Audio.orig_Loop_string orig, string path)
    {
        var instance = orig(path);
        TrackInstance(instance);
        return instance;
    }

    private FMOD.Studio.EventInstance OnLoopStringParam(
        On.Celeste.Audio.orig_Loop_string_string_float orig, string path, string param, float value)
    {
        var instance = orig(path, param, value);
        TrackInstance(instance);
        return instance;
    }

    private FMOD.Studio.EventInstance OnLoopPosition(
        On.Celeste.Audio.orig_Loop_string_Vector2 orig, string path, Vector2 position)
    {
        var instance = orig(path, position);
        TrackInstance(instance);
        return instance;
    }

    private FMOD.Studio.EventInstance OnLoopPositionParam(
        On.Celeste.Audio.orig_Loop_string_Vector2_string_float orig,
        string path, Vector2 position, string param, float value)
    {
        var instance = orig(path, position, param, value);
        TrackInstance(instance);
        return instance;
    }

    private static bool IsMusicPath(string path)
    {
        return !string.IsNullOrEmpty(path)
            && (path.StartsWith("event:/music/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("event:/new_content/music/", StringComparison.OrdinalIgnoreCase));
    }

    // ---- SoundSource：挂在实体上的循环音（凯文块冲锋、回程等）----

    private SoundSource OnSoundSourcePlay(
        On.Celeste.SoundSource.orig_Play orig, SoundSource self, string path, string param, float value)
    {
        // 同一个 SoundSource 再 Play 时，先收掉上一次的自定义通道，避免叠音。
        StopSourceChannel(self);

        var settings = Settings;
        if (!string.IsNullOrEmpty(path) && settings != null && settings.SfxProbe)
        {
            RecordProbe(path);
        }

        if (!bypassOverride && settings != null && settings.Enabled && !string.IsNullOrEmpty(path)
            && TryResolveSourceFile(path, out var file))
        {
            if (PlaySourceFile(self, path, file))
            {
                // 不调 orig：原版事件不播；EventName 记下来，和其它逻辑/日志保持可读。
                self.EventName = path;
                return self;
            }
        }

        var result = orig(self, path, param, value);
        TrackSoundSourceInstance(self);
        return result;
    }

    private SoundSource OnSoundSourceStop(
        On.Celeste.SoundSource.orig_Stop orig, SoundSource self, bool allowFadeout)
    {
        StopSourceChannel(self);
        return orig(self, allowFadeout);
    }

    private void OnSoundSourceRemoved(
        On.Celeste.SoundSource.orig_Removed orig, SoundSource self, Monocle.Entity entity)
    {
        StopSourceChannel(self);
        orig(self, entity);
    }

    // 退关/换场景走的是 EntityRemoved / SceneEnd，不经过 Removed；
    // 不在这里收掉，无限循环的自定义通道会一直响到大地图。
    private void OnSoundSourceEntityRemoved(
        On.Celeste.SoundSource.orig_EntityRemoved orig, SoundSource self, Monocle.Scene scene)
    {
        StopSourceChannel(self);
        orig(self, scene);
    }

    private void OnSoundSourceSceneEnd(
        On.Celeste.SoundSource.orig_SceneEnd orig, SoundSource self, Monocle.Scene scene)
    {
        StopSourceChannel(self);
        orig(self, scene);
    }

    /// <summary>实体绑定优先，其次旧的按路径映射；解析不到返回 false（原版透传）。</summary>
    private bool TryResolveSourceFile(string path, out string file)
    {
        file = null;

        var slot = SfxSlots.Find(path);
        if (slot != null && ResolveBindingFile(slot, out var boundFile))
        {
            file = boundFile;
            return true;
        }

        if (fileMap.Count == 0 && folderMap.Count == 0)
        {
            return false;
        }

        if (!TryResolve(path, out var files) || files == null || files.Count == 0)
        {
            return false;
        }

        file = files.Count == 1 ? files[0] : files[random.Next(files.Count)];
        return true;
    }

    private static bool IsLoopEvent(string path)
        => !string.IsNullOrEmpty(path) && path.IndexOf("_loop", StringComparison.OrdinalIgnoreCase) >= 0;

    private bool PlaySourceFile(SoundSource self, string eventPath, string file)
    {
        if (self == null)
        {
            return false;
        }

        var loop = IsLoopEvent(eventPath);
        if (!TryPlayLowLevel(file, loop, out var channel))
        {
            return false;
        }

        activeSourceChannels[self] = channel;
        return true;
    }

    private void StopSourceChannel(SoundSource self)
    {
        if (self == null || !activeSourceChannels.TryGetValue(self, out var channel))
        {
            return;
        }

        activeSourceChannels.Remove(self);
        if (channel == null)
        {
            return;
        }

        try
        {
            channel.stop();
        }
        catch
        {
            // 已停止的通道无需处理。
        }
    }

    private void StopAllSourceChannels()
    {
        foreach (var channel in activeSourceChannels.Values)
        {
            if (channel == null)
            {
                continue;
            }
            try
            {
                channel.stop();
            }
            catch
            {
                // 已停止的通道无需处理。
            }
        }
        activeSourceChannels.Clear();
    }

    private void OnAudioUpdate(On.Celeste.Audio.orig_Update orig)
    {
        orig();

        // 试听实例播完就释放，并在关卡仍暂停时把总线冻回去；
        // _loop 类事件自己不会停，超过 PreviewMaxSeconds 强制收掉。
        if (activePreviewInstance != null)
        {
            var ok = activePreviewInstance.getPlaybackState(out var state) == FMOD.RESULT.OK;
            // 用真实时间，不用 Scene.TimeActive：跨场景时 TimeActive 会变小，超时永远不触发。
            var expired = (DateTime.UtcNow - previewStartUtc).TotalSeconds >= PreviewMaxSeconds;
            if (!ok || state == FMOD.Studio.PLAYBACK_STATE.STOPPED || expired)
            {
                StopPreviewInstance(restorePause: true);
            }
        }

        var probeSettings = Settings;
        if (probeSettings != null)
        {
            var probeDown = probeSettings.ProbeKey?.Check == true;
            if (probeDown && !probeKeyDown)
            {
                probeSettings.SfxProbe = !probeSettings.SfxProbe;
                if (!probeSettings.SfxProbe)
                {
                    probe.Clear();
                }
            }
            probeKeyDown = probeDown;

            // 试听键：菜单里高亮的实体行由 SlotButton.Render 记录，这里按「刚按下」触发一次。
            var previewDown = probeSettings.PreviewKey?.Check == true;
            if (previewDown && !previewKeyDown)
            {
                var slot = CustomSfxSettings.SlotButton.GetHighlightedSlot();
                if (slot != null)
                {
                    PreviewActive(slot);
                }
            }
            previewKeyDown = previewDown;
        }

        UpdateSourceChannels();

        if (activeChannels.Count == 0)
        {
            return;
        }

        var volume = CurrentSfxVolume();
        for (var i = activeChannels.Count - 1; i >= 0; i--)
        {
            var channel = activeChannels[i];
            if (channel == null)
            {
                activeChannels.RemoveAt(i);
                continue;
            }

            try
            {
                var result = channel.isPlaying(out var playing);
                if (result != FMOD.RESULT.OK || !playing)
                {
                    activeChannels.RemoveAt(i);
                    continue;
                }
                channel.setVolume(volume);
            }
            catch
            {
                activeChannels.RemoveAt(i);
            }
        }
    }

    // ---------------------------------------------------------------------
    // 播放
    // ---------------------------------------------------------------------

    /// <summary>绕过自定义覆盖，直接播放原版 event（试听用）。</summary>
    public void PreviewOriginal(SfxSlot slot)
    {
        if (slot == null || slot.Events == null || slot.Events.Length == 0)
        {
            return;
        }

        StopPreviewInstance(restorePause: false);

        // 关卡暂停时 gameplay_sfx 总线被冻住，试听会排队。解冻之前先把其它原版实例逐个冻住，
        // 否则暂停前还在循环的实体音（比如凯文块冲锋）会跟着总线一起醒过来，和试听叠在一起。
        PauseOtherGameplayInstances();
        PauseAmbienceBus();

        if (Audio.PauseGameplaySfx)
        {
            Audio.PauseGameplaySfx = false;
            previewUnpausedGameplayBus = true;
        }

        var ev = slot.Events[0];
        Logger.Log(LogLevel.Info, Tag, "试听原版：" + ev);
        bypassOverride = true;
        try
        {
            activePreviewInstance = Audio.Play(ev);
            previewStartUtc = DateTime.UtcNow;
        }
        finally
        {
            bypassOverride = false;
        }

        // 事件不存在时 Audio.Play 会返回空；别把总线一直晾在解冻状态。
        if (activePreviewInstance == null)
        {
            StopPreviewInstance(restorePause: true);
        }
    }

    private void StopPreviewInstance(bool restorePause)
    {
        StopPreviewChannel();

        if (activePreviewInstance != null)
        {
            try
            {
                activePreviewInstance.stop(FMOD.Studio.STOP_MODE.IMMEDIATE);
                activePreviewInstance.release();
            }
            catch
            {
                // 已停止的实例忽略。
            }
            activePreviewInstance = null;
        }

        if (!restorePause)
        {
            return;
        }

        // 先解冻别的实例，再把总线冻回去；顺序反了会把它们锁死在暂停状态。
        ResumeOtherGameplayInstances();
        RestoreAmbienceBus();

        if (previewUnpausedGameplayBus)
        {
            previewUnpausedGameplayBus = false;

            // 暂停菜单里 Engine.Scene 是 OuiModOptions，不是 Level —— 旧代码只认
            // Level{Paused:true}，于是在菜单里永远冻不回去，总线一直解冻着。
            // 只要没回到「正在玩」的关卡，就把游戏原本的暂停状态还回去。
            var backInRunningLevel = Engine.Scene is Level level && !level.Paused;
            if (!backInRunningLevel)
            {
                Audio.PauseGameplaySfx = true;
            }
        }
    }

    // ---- 试听自定义文件（走底层通道，不受暂停总线影响） ----

    private void PlayPreviewFile(string file)
    {
        if (string.IsNullOrEmpty(file))
        {
            return;
        }

        StopPreviewChannel();
        if (!TryPlayLowLevel(file, false, out var channel))
        {
            return;
        }

        activePreviewChannel = channel;
        activeChannels.Add(channel);
    }

    private void StopPreviewChannel()
    {
        if (activePreviewChannel == null)
        {
            return;
        }

        try
        {
            activePreviewChannel.stop();
        }
        catch
        {
            // 已停止的通道无需处理。
        }
        activePreviewChannel = null;
    }

    // ---- 试听期间冻结其它原版实例 ----

    private void TrackInstance(FMOD.Studio.EventInstance instance)
    {
        if (bypassOverride || instance == null)
        {
            return;
        }

        if (trackedInstances.Count > 96)
        {
            PruneTrackedInstances();
        }

        trackedInstances.Add(instance);
    }

    private void TrackSoundSourceInstance(SoundSource self)
    {
        if (bypassOverride || self == null || SoundSourceInstanceField == null)
        {
            return;
        }

        try
        {
            if (SoundSourceInstanceField.GetValue(self) is FMOD.Studio.EventInstance instance)
            {
                TrackInstance(instance);
            }
        }
        catch
        {
            // 反射失败就当没这回事，不影响播放。
        }
    }

    private void PruneTrackedInstances()
    {
        for (var i = trackedInstances.Count - 1; i >= 0; i--)
        {
            var instance = trackedInstances[i];
            try
            {
                if (instance.getPlaybackState(out var state) != FMOD.RESULT.OK
                    || state == FMOD.Studio.PLAYBACK_STATE.STOPPED)
                {
                    trackedInstances.RemoveAt(i);
                }
            }
            catch
            {
                trackedInstances.RemoveAt(i);
            }
        }
    }

    /// <summary>把正在播的原版实例逐个暂停（总线解冻后它们也不会醒）。</summary>
    private void PauseOtherGameplayInstances()
    {
        // 连按试听时不要第二次清空列表，否则第一次暂停的实例会丢失、之后没人解冻。
        if (previewPausedOtherInstances)
        {
            return;
        }
        previewPausedOtherInstances = true;

        PruneTrackedInstances();
        pausedForPreview.Clear();

        foreach (var instance in trackedInstances)
        {
            try
            {
                if (instance.getPlaybackState(out var state) == FMOD.RESULT.OK
                    && state == FMOD.Studio.PLAYBACK_STATE.PLAYING)
                {
                    instance.setPaused(true);
                    pausedForPreview.Add(instance);
                }
            }
            catch
            {
                // 已释放的实例忽略。
            }
        }
    }

    private void ResumeOtherGameplayInstances()
    {
        previewPausedOtherInstances = false;
        foreach (var instance in pausedForPreview)
        {
            try
            {
                instance.setPaused(false);
            }
            catch
            {
                // 已释放的实例忽略。
            }
        }
        pausedForPreview.Clear();
    }

    /// <summary>环境风声单独一条子总线（bus:/gameplay_sfx/ambience），试听时它也要静。</summary>
    private void PauseAmbienceBus()
    {
        if (previewPausedAmbienceBus)
        {
            return;
        }

        try
        {
            if (!Audio.BusPaused(AmbienceBus, null))
            {
                Audio.BusPaused(AmbienceBus, true);
                previewPausedAmbienceBus = true;
            }
        }
        catch
        {
            // 总线不存在时忽略。
        }
    }

    private void RestoreAmbienceBus()
    {
        if (!previewPausedAmbienceBus)
        {
            return;
        }

        previewPausedAmbienceBus = false;
        try
        {
            Audio.BusPaused(AmbienceBus, false);
        }
        catch
        {
            // 总线不存在时忽略。
        }
    }

    private bool TryPlay(string path)
    {
        if (bypassOverride)
        {
            return false;
        }

        var settings = Settings;
        if (settings == null)
        {
            return false;
        }

        if (settings.SfxProbe)
        {
            RecordProbe(path);
        }

        if (!settings.Enabled || string.IsNullOrEmpty(path))
        {
            return false;
        }

        // 1) 实体绑定优先（纯内存查表）
        var slot = SfxSlots.Find(path);
        if (slot != null && ResolveBindingFile(slot, out var boundFile))
        {
            if (PlayFile(boundFile))
            {
                return true;
            }
        }

        // 2) 旧路径映射兜底（纯内存）
        if (fileMap.Count == 0 && folderMap.Count == 0)
        {
            return false;
        }

        if (!TryResolve(path, out var files))
        {
            return false;
        }

        return PlayFiles(files);
    }

    private bool PlayFiles(List<string> files)
    {
        if (files == null || files.Count == 0)
        {
            return false;
        }

        var file = files.Count == 1 ? files[0] : files[random.Next(files.Count)];
        return PlayFile(file);
    }

    private bool PlayFile(string file)
    {
        if (!TryPlayLowLevel(file, false, out var channel))
        {
            return false;
        }

        activeChannels.Add(channel);
        return true;
    }

    /// <summary>播放一个散装音频文件；loop=true 时以 LOOP_NORMAL 加载并无限循环。</summary>
    private bool TryPlayLowLevel(string file, bool loop, out FMOD.Channel channel)
    {
        channel = default;
        try
        {
            if (!Celeste.Audio.AudioInitialized)
            {
                return false;
            }

            var studio = Celeste.Audio.System;
            if (studio == null || studio.getLowLevelSystem(out var low) != FMOD.RESULT.OK)
            {
                return false;
            }

            if (!TryGetSound(low, file, loop, out var sound))
            {
                return false;
            }

            var playResult = low.playSound(sound, null, false, out channel);
            if (playResult != FMOD.RESULT.OK || channel == null)
            {
                Logger.Log(LogLevel.Warn, Tag, "播放音频文件 '" + file + "' 失败：" + playResult);
                channel = default;
                return false;
            }

            if (loop)
            {
                try
                {
                    channel.setLoopCount(-1);
                }
                catch
                {
                    // 不支持循环的通道忽略，至少能播一次。
                }
            }

            channel.setVolume(CurrentSfxVolume());
            return true;
        }
        catch (Exception e)
        {
            Logger.Log(LogLevel.Warn, Tag, "播放音频文件 '" + file + "' 出错：" + e.Message);
            channel = default;
            return false;
        }
    }

    /// <summary>按「文件 + 是否循环」缓存 Sound；循环与一次性必须分开，否则会互相覆盖模式。</summary>
    private bool TryGetSound(FMOD.System low, string file, bool loop, out FMOD.Sound sound)
    {
        sound = default;
        var key = loop ? file + "|loop" : file;
        if (soundCache.TryGetValue(key, out sound) && sound != null)
        {
            return true;
        }

        var mode = loop ? FMOD.MODE.LOOP_NORMAL : FMOD.MODE.DEFAULT;
        var loadResult = low.createSound(file, mode, out sound);
        if (loadResult != FMOD.RESULT.OK || sound == null)
        {
            Logger.Log(LogLevel.Warn, Tag, "无法加载音频文件 '" + file + "'：" + loadResult);
            sound = default;
            return false;
        }

        soundCache[key] = sound;
        return true;
    }

    /// <summary>实体循环音：音量跟随 SfxVolume，游戏暂停时一起暂停，被实体停掉后从表里移除。</summary>
    private void UpdateSourceChannels()
    {
        if (activeSourceChannels.Count == 0)
        {
            return;
        }

        // 试听期间总线是解冻的，但我们自己的循环音仍要保持暂停，别和试听叠在一起。
        var paused = Audio.PauseGameplaySfx || activePreviewInstance != null;
        var volume = CurrentSfxVolume();
        List<SoundSource> dead = null;

        foreach (var kv in activeSourceChannels)
        {
            var source = kv.Key;
            var channel = kv.Value;
            if (channel == null)
            {
                (dead ??= new List<SoundSource>()).Add(source);
                continue;
            }

            // 退关/换场景后实体已经离开场景（Scene 为 null）。注意不能拿 source.Scene 和
            // Engine.Scene 比：暂停菜单里 Engine.Scene 是 OuiModOptions，关卡里的音效会被误判成死掉。
            if (source == null || source.Scene == null)
            {
                (dead ??= new List<SoundSource>()).Add(source);
                continue;
            }

            try
            {
                channel.setVolume(volume);
                channel.setPaused(paused);

                // 暂停中的通道 isPlaying 不可靠，等恢复后再判断；一次性音效的清理逻辑不动。
                if (!paused)
                {
                    var result = channel.isPlaying(out var playing);
                    if (result != FMOD.RESULT.OK || !playing)
                    {
                        (dead ??= new List<SoundSource>()).Add(source);
                    }
                }
            }
            catch
            {
                (dead ??= new List<SoundSource>()).Add(source);
            }
        }

        if (dead == null)
        {
            return;
        }

        foreach (var source in dead)
        {
            StopSourceChannel(source);
        }
    }

    private static float CurrentSfxVolume()
    {
        try
        {
            return Celeste.Audio.AudioInitialized ? Celeste.Audio.SfxVolume : 1f;
        }
        catch
        {
            return 1f;
        }
    }

    private void StopAllChannels()
    {
        foreach (var channel in activeChannels)
        {
            if (channel == null)
            {
                continue;
            }
            try
            {
                channel.stop();
            }
            catch
            {
                // 已经停止的通道无需处理。
            }
        }
        activeChannels.Clear();
        StopAllSourceChannels();
    }

    private void ReleaseSounds()
    {
        foreach (var sound in soundCache.Values)
        {
            if (sound == null)
            {
                continue;
            }
            try
            {
                sound.release();
            }
            catch
            {
                // 已释放的句柄忽略。
            }
        }
        soundCache.Clear();
    }

    // ---------------------------------------------------------------------
    // 旧路径映射
    // ---------------------------------------------------------------------

    private void Scan()
    {
        var root = PackRoot;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            Logger.Log(LogLevel.Info, Tag, "音效包目录不存在，跳过扫描：" + root);
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (!IsAudioFile(file))
                {
                    continue;
                }

                var rel = Path.GetRelativePath(root, file);
                var eventPath = Path.ChangeExtension(rel, null)?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(eventPath) && !fileMap.ContainsKey(eventPath))
                {
                    fileMap[eventPath] = file;
                }

                var dir = Path.GetDirectoryName(rel)?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(dir))
                {
                    if (!folderMap.TryGetValue(dir, out var list))
                    {
                        list = new List<string>();
                        folderMap[dir] = list;
                    }
                    list.Add(file);
                }
            }
        }
        catch (Exception e)
        {
            Logger.Log(LogLevel.Warn, Tag, "扫描音效包出错：" + e.Message);
        }

        Logger.Log(LogLevel.Info, Tag,
            "已扫描音效包 '" + CurrentPack + "'：文件映射 " + fileMap.Count + " 条，目录映射 " + folderMap.Count + " 条。");
    }

    /// <summary>旧路径映射查表（纯内存，无磁盘 IO）。</summary>
    private bool TryResolve(string path, out List<string> files)
    {
        files = null;

        var rel = SfxSlots.Normalize(path);
        if (string.IsNullOrEmpty(rel))
        {
            return false;
        }

        if (fileMap.TryGetValue(rel, out var file))
        {
            files = new List<string>(1) { file };
            return true;
        }

        if (folderMap.TryGetValue(rel, out var list) && list.Count > 0)
        {
            files = list;
            return true;
        }

        return false;
    }

    private static bool IsAudioFile(string file)
    {
        var ext = Path.GetExtension(file);
        if (string.IsNullOrEmpty(ext))
        {
            return false;
        }

        foreach (var known in AudioExtensions)
        {
            if (ext.Equals(known, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------------
    // 音效探针
    // ---------------------------------------------------------------------

    private static double Now => Engine.Scene?.TimeActive ?? 0;

    private void RecordProbe(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        // 界面音效不进探针（上下选择的 rollover/button_select 会把采集列表刷掉）；
        // 界面实体仍然可以在菜单里被替换，只是探针不记录它们。
        var normalized = SfxSlots.Normalize(path);
        if (normalized != null &&
            (normalized.StartsWith("ui/", StringComparison.OrdinalIgnoreCase) ||
             normalized.StartsWith("new_content/ui/", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var now = Now;
        probe.Add(new ProbeEntry { Path = path, Time = now });
        if (probe.Count > ProbeMaxEntries)
        {
            probe.RemoveRange(0, probe.Count - ProbeMaxEntries);
        }

        // 同一路径 3 秒内只写一次 Verbose 日志，避免高频同步写 log.txt 造成卡顿。
        if (!lastProbeLogTime.TryGetValue(path, out var last) || now - last >= 3.0 || now < last)
        {
            lastProbeLogTime[path] = now;
            Logger.Log(LogLevel.Verbose, Tag, "探针：" + path);
        }
    }

    private void OnLevelAfterRender(On.Celeste.Level.orig_AfterRender orig, Level self)
    {
        orig(self);

        if (Settings?.SfxProbe != true || probe.Count == 0)
        {
            return;
        }

        var now = Now;
        var count = 0;
        for (var i = probe.Count - 1; i >= 0 && count < ProbeMaxLines; i--)
        {
            var age = now - probe[i].Time;
            if (age < 0 || age > ProbeFadeSeconds)
            {
                continue;
            }
            probeLines[count] = probe[i].Path;
            probeAlphas[count] = 1f - (float)(age / ProbeFadeSeconds);
            count++;
        }

        if (count == 0)
        {
            return;
        }

        try
        {
            Draw.SpriteBatch.Begin(
                SpriteSortMode.Deferred,
                BlendState.AlphaBlend,
                SamplerState.LinearClamp,
                DepthStencilState.None,
                RasterizerState.CullNone);

            var y = 8f;
            for (var i = 0; i < count; i++)
            {
                Draw.SpriteBatch.DrawString(
                    Draw.DefaultFont, probeLines[i], new Vector2(8f, y), Color.White * probeAlphas[i]);
                y += 12f;
            }

            Draw.SpriteBatch.End();
        }
        catch (Exception e)
        {
            Logger.Log(LogLevel.Warn, Tag, "绘制音效探针出错：" + e.Message);
        }
    }
}
