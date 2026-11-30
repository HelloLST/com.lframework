using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Cysharp.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace LFramework
{
    /// <summary>
    /// 缺 key 时的回退策略（0.10.4 / 打磨台账 H1）。
    /// </summary>
    public enum MissingKeyFallback
    {
        /// <summary>返回空字符串（默认）：发布包里绝不把 key 露给玩家。</summary>
        Empty = 0,

        /// <summary>返回 key 本身：旧行为（0.10.3 及以前），便于把 key 当占位文本用。</summary>
        Key = 1,

        /// <summary>返回 <see cref="LocalizationManager.Placeholder"/>（默认 "--"）。</summary>
        Placeholder = 2,
    }

    public class LocalizationManager : SingletonBase<LocalizationManager>, IModule
    {
        private LocalizationManager()
        { }

        // 默认配置文件名（StreamingAssets 下的 JSON，运行时不再依赖 EPPlus 解析 xlsx）
        private const string k_DefaultConfigName = "Localization.json";

        // 当前的语言
        private Language m_Language = Language.Chinese;

        public Language Language => m_Language;

        public string ConfigPath { get => m_ConfigPath; set => m_ConfigPath = value; }

        // 配置文件路径
        private string m_ConfigPath;

        // 每种语言一份 key→value 字典；切换语言不重读表
        private Dictionary<Language, Dictionary<string, string>> m_LanguageTable;

        // 当前语言对应的字典
        private Dictionary<string, string> m_CurrentTable;

        // 注册的回调
        private Action m_Callback;

        private bool isLoadCompleted;

        // 已报告过的缺失 key：同一个 key 只报一次。
        // UI 每次刷新都会取一遍文本，缺一个 key 就能把日志刷满 —— 这条去重是 H1 的一部分。
        private readonly HashSet<string> m_ReportedMissingKeys = new HashSet<string>();

        /// <summary>
        /// 缺 key 时的回退策略（0.10.4 / 打磨台账 H1）。默认 <see cref="MissingKeyFallback.Empty"/>：
        /// 旧实现返回 key 本身，于是发布包里玩家看到的是 "UI_Main_BtnStart" 这样的开发标识。
        /// 需要旧行为时显式设为 <see cref="MissingKeyFallback.Key"/>。
        /// </summary>
        public MissingKeyFallback Fallback { get; set; } = MissingKeyFallback.Empty;

        /// <summary><see cref="MissingKeyFallback.Placeholder"/> 时返回的占位文本。</summary>
        public string Placeholder { get; set; } = "--";

        protected override void Init()
        {
            ConfigPath = k_DefaultConfigName;
            m_LanguageTable = new Dictionary<Language, Dictionary<string, string>>();
            // 不在此自动加载与切语言；由业务（GameLaunch）显式调用 InitializeAsync。
        }

        /// <summary>
        /// 一次性完成"加载配置表 + 设置初始语言"。推荐在 GameLaunch.Start 中使用。
        /// </summary>
        /// <param name="initialLanguage">初始语言（可来自 Inspector / 外部配置）</param>
        /// <param name="configName">可选：覆盖默认表名（StreamingAssets 下的 JSON 文件）</param>
        public async UniTask InitializeAsync(Language initialLanguage, string configName = null)
        {
            if (!string.IsNullOrEmpty(configName))
            {
                ConfigPath = configName;
            }
            await LoadConfigAsync(ConfigPath);
            SetLanguage(initialLanguage);
        }

        /// <summary>
        /// 重新加载配置表（外部表更新后调用）；保持当前语言并触发 UI 刷新。
        /// </summary>
        public async UniTask ReloadAsync(string configName = null)
        {
            if (!string.IsNullOrEmpty(configName))
            {
                ConfigPath = configName;
            }
            isLoadCompleted = false;
            await LoadConfigAsync(ConfigPath);
            SetLanguage(m_Language); // 用当前语言刷新一次，触发 UI 重读
        }

        // 设置语言
        public void SetLanguage(Language language)
        {
            if (!isLoadCompleted)
            {
                LogManager.Warning($"[Localization] 配置表尚未加载，切换到 {language} 后字典为空。请先调用 LoadConfigAsync / InitializeAsync。");
            }

            m_Language = language;

            // 语言变了，缺 key 的结论也要重算（同一条 key 在另一种语言下可能并不缺）
            m_ReportedMissingKeys.Clear();

            if (m_LanguageTable.TryGetValue(m_Language, out var table))
            {
                m_CurrentTable = table;
            }
            else
            {
                LogManager.Warning($"[Localization] 语言 {m_Language} 未在配置表中找到，回退为空字典");
                m_CurrentTable = new Dictionary<string, string>();
            }

            // 无条件广播：首次设置语言时也应让已订阅 ChangeLanguage 的 UI 刷新一次
            m_Callback?.Invoke();
            EventCenter.TriggerEvent(LocalizationEventKeys.ChangeLanguage);
        }

        // 同步加载配置（旧接口保留，内部同样读取 JSON）
        public void LoadConfig(string configName)
        {
            string filePath = Path.Combine(Application.streamingAssetsPath, configName);
            if (!File.Exists(filePath))
            {
                LogManager.Error($"[Localization] 配置文件不存在: {filePath}");
                return;
            }

            try
            {
                var parsed = ParseConfig(filePath);
                if (parsed == null)
                {
                    LogManager.Error($"[Localization] 配置文件解析失败（缺少语言列）: {filePath}");
                    return;
                }
                m_LanguageTable = parsed;
                isLoadCompleted = true;
                m_ReportedMissingKeys.Clear();   // 表换了，缺 key 结论重算
            }
            catch (Exception e)
            {
                LogManager.Error($"[Localization] 读取 JSON 失败: {e}");
            }
        }

        // 异步加载配置，避免启动时同步 IO 阻塞主线程
        public async UniTask LoadConfigAsync(string configName)
        {
            string filePath = Path.Combine(Application.streamingAssetsPath, configName);
            if (!File.Exists(filePath))
            {
                LogManager.Error($"[Localization] 配置文件不存在: {filePath}（请先通过菜单 LFramework/Localization/导出 Excel 到 JSON 生成）");
                return;
            }

            try
            {
                var parsed = await UniTask.RunOnThreadPool(() => ParseConfig(filePath));
                if (parsed == null)
                {
                    LogManager.Error($"[Localization] 配置文件解析失败（缺少语言列）: {filePath}");
                    return;
                }

                m_LanguageTable = parsed;
                isLoadCompleted = true;
                m_ReportedMissingKeys.Clear();   // 表换了，缺 key 结论重算
            }
            catch (Exception e)
            {
                LogManager.Error($"[Localization] 异步读取 JSON 失败: {e}");
            }
        }

        /// <summary>
        /// 解析 JSON：{"Chinese": {"key": "值", ...}, "English": {...}}
        /// 语言键必须是 Language 枚举名（Chinese / English ...）
        /// </summary>
        private static Dictionary<Language, Dictionary<string, string>> ParseConfig(string filePath)
        {
            string json = File.ReadAllText(filePath);
            JObject root;
            try
            {
                root = JObject.Parse(json);
            }
            catch (Exception e)
            {
                LogManager.Error($"[Localization] JSON 解析失败: {e.Message}");
                return null;
            }

            if (root == null || root.Count == 0)
            {
                return null;
            }

            var result = new Dictionary<Language, Dictionary<string, string>>();
            foreach (var langProp in root.Properties())
            {
                if (!Enum.TryParse(langProp.Name, true, out Language lang))
                {
                    continue;
                }

                var dict = new Dictionary<string, string>();
                if (langProp.Value is JObject langObj)
                {
                    foreach (var kv in langObj.Properties())
                    {
                        dict[kv.Name] = kv.Value?.ToString() ?? string.Empty;
                    }
                }
                result[lang] = dict;
            }

            if (result.Count == 0)
            {
                LogManager.Error("[Localization] 配置文件中未识别到任何语言键，请使用语言枚举名（Chinese / English ...）");
                return null;
            }
            return result;
        }

        // 获取本地化数据（缺 key 时按 Fallback 回退，并按去重规则记一次日志）
        public string GetLocalizationData(string key)
        {
            if (m_CurrentTable == null)
            {
                ReportMissingKey(key, "当前语言字典未初始化");
                return ResolveFallback(key);
            }

            if (!m_CurrentTable.TryGetValue(key, out string data))
            {
                ReportMissingKey(key, "key 不存在");
                return ResolveFallback(key);
            }
            return data;
        }

        /// <summary>
        /// 静默取本地化数据：命中才返回 true。
        ///
        /// 与 <see cref="GetLocalizationData"/> 的区别：**不写日志、不参与缺 key 去重**，
        /// 让调用方自己决定怎么处理（例如资源类 key 缺失时干脆不加载）。
        /// </summary>
        public bool TryGetLocalizationData(string key, out string value)
        {
            value = null;
            if (key == null || m_CurrentTable == null) return false;
            return m_CurrentTable.TryGetValue(key, out value);
        }

        /// <summary>按当前 <see cref="Fallback"/> 解析缺 key 的返回值（不写日志）。</summary>
        public string ResolveFallback(string key)
        {
            switch (Fallback)
            {
                case MissingKeyFallback.Key:
                    return key ?? string.Empty;

                case MissingKeyFallback.Placeholder:
                    return Placeholder ?? string.Empty;

                default:
                    return string.Empty;
            }
        }

        /// <summary>
        /// 记录一次缺失：开发期（编辑器 / DEVELOPMENT_BUILD）报 Error，发布期报 Warning；
        /// 同一个 key 在"同一次表加载 / 同一种语言"下只报一次。
        /// </summary>
        private void ReportMissingKey(string key, string reason)
        {
            if (!m_ReportedMissingKeys.Add(key ?? string.Empty)) return;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            LogManager.Error(
                $"[Localization] {reason}: {key}（开发期界面显示 ⟨{key}⟩，请补齐配置表；" +
                $"发布包按 Fallback={Fallback} 回退）");
#else
            LogManager.Warning(
                $"[Localization] {reason}: {key}（发布包按 Fallback={Fallback} 回退，界面不会显示 key）");
#endif
        }

        /// <summary>
        /// 清空网络图片缓存并销毁其持有的 Sprite / Texture2D（H4）。
        ///
        /// 切场景 / 进后台想主动把显存压下去时调用。以前业务只能引用框架内部的
        /// <see cref="NetSpriteCache"/>，等于逼迫调用方知道实现细节。
        /// </summary>
        public void ClearNetSpriteCache() => NetSpriteCache.Clear();

        /// <summary>当前网络图片缓存条目数（诊断用，H4）。</summary>
        public int NetSpriteCacheCount => NetSpriteCache.Count;

        // 是否包含指定 key
        public bool HasKey(string key)
        {
            return m_CurrentTable != null && m_CurrentTable.ContainsKey(key);
        }

        // 注册更改语言后的回调
        public void Register(Action callback)
        {
            m_Callback += callback;
        }

        // 取消注册回调
        public void Unregister(Action callback)
        {
            m_Callback -= callback;
        }

        #region IModule 实现

        public string DisplayName => GetType().Name;
        public UniTask InitializeAsync() => UniTask.CompletedTask;
        public void Dispose() { }

        #endregion
    }
}
