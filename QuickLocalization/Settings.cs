using System;
using System.Collections.Generic;
using UnityModManagerNet;

namespace QuickLocalization
{
    /// <summary>
    /// 持久化到 Mods/QuickLocalization/Settings.xml 的用户设置（升级 Mod 时不会被覆盖）。
    /// </summary>
    [Serializable]
    public class QuickLocalizationSettings : UnityModManager.ModSettings
    {
        /// <summary>游戏启动初始化完成后自动检查远程汉化包更新。</summary>
        public bool AutoCheckUpdatesOnStartup = true;

        /// <summary>启动检查发现已下载的汉化包有更新时，是否自动静默下载并重载（默认关闭）。</summary>
        public bool AutoUpdatePacksOnStartup = false;

        /// <summary>启动检查时顺便检测 QuickLocalization 本体版本更新。</summary>
        public bool CheckSelfUpdateOnStartup = true;

        /// <summary>是否在启用了的中文环境下实时记录游戏内出现的未汉化文本（用于导出反馈）。</summary>
        public bool RecordUntranslatedFeedback = false;

        /// <summary>单次 HTTP 请求超时秒数（5-60 秒）。</summary>
        public int HttpTimeoutSeconds = 12;

        /// <summary>TTT 汉化找不到对应原 Mod 语言文件时是否将其记为黄色警告（默认关闭，改为静默统计跳过数）。</summary>
        public bool WarnMissingTttTargetMod = false;

        /// <summary>在「未汉化Mod检测」列表中是否显示纯功能/无文本 Mod（默认折叠隐藏）。</summary>
        public bool ShowNoTextModsInAudit = false;

        /// <summary>用户自定义的额外镜像源（优先于 config.json 中的默认镜像尝试）。</summary>
        public List<string> CustomBaseUrls = new List<string>();

        public static QuickLocalizationSettings LoadSafe(UnityModManager.ModEntry modEntry)
        {
            QuickLocalizationSettings settings;
            try
            {
                settings = Load<QuickLocalizationSettings>(modEntry) ?? new QuickLocalizationSettings();
            }
            catch (Exception e)
            {
                modEntry?.Logger?.Error($"读取 Settings.xml 失败，使用默认配置: {e.Message}");
                settings = new QuickLocalizationSettings();
            }

            if (settings.CustomBaseUrls == null)
            {
                settings.CustomBaseUrls = new List<string>();
            }
            if (settings.HttpTimeoutSeconds < 5 || settings.HttpTimeoutSeconds > 60)
            {
                settings.HttpTimeoutSeconds = 12;
            }
            return settings;
        }

        public void SaveSafe(UnityModManager.ModEntry modEntry)
        {
            try
            {
                Save(modEntry);
            }
            catch (Exception e)
            {
                modEntry?.Logger?.Error($"保存 Settings.xml 失败: {e.Message}");
            }
        }
    }
}
