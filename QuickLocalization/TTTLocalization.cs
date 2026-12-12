using System;
using System.Collections.Generic;
using Kingmaker.Localization;
using Kingmaker.Localization.Shared;
using Newtonsoft.Json;
using QuickLocalization.Core;

namespace QuickLocalization;

/// <summary>
/// Contains and manages TTT localization for all available languages.
/// </summary>
[JsonObject(MemberSerialization.OptIn)]
public class TTTMultiLocalizationPack
{
    public TTTMultiLocalizationPack() { }

    [JsonProperty(PropertyName = "LocalizedStrings")]
    public List<TTTMultiLocaleString> Strings = new List<TTTMultiLocaleString>();

    [JsonProperty]
    public string ModPath;

    public List<MultiLocaleString> GetMulStringList()
    {
        var list = new List<MultiLocaleString>(Strings.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var localeString in Strings)
        {
            if (localeString == null || string.IsNullOrEmpty(localeString.Key)) continue;
            if (seen.Add(localeString.Key))
            {
                list.Add(new MultiLocaleString
                {
                    Key = localeString.Key,
                    ProcessTemplates = localeString.ProcessTemplates,
                    enGB = localeString.enGB,
                    ruRU = localeString.ruRU,
                    deDE = localeString.deDE,
                    esES = localeString.esES,
                    frFR = localeString.frFR,
                    zhCN = localeString.zhCN
                });
            }
        }

        return list;
    }

    [JsonObject(MemberSerialization.OptIn)]
    public class TTTMultiLocaleString : ITttLocaleEntry<TTTMultiLocaleString>
    {
        [JsonProperty]
        public string Key;

        [JsonProperty]
        public string SimpleName;

        [JsonProperty]
        public bool ProcessTemplates;

        [JsonProperty]
        public string enGB = "";

        [JsonProperty]
        public string ruRU;

        [JsonProperty]
        public string deDE;

        [JsonProperty]
        public string frFR;

        [JsonProperty]
        public string zhCN;

        [JsonProperty]
        public string esES;

        string ITttLocaleEntry<TTTMultiLocaleString>.Key
        {
            get => Key;
            set => Key = value;
        }

        string ITttLocaleEntry<TTTMultiLocaleString>.SimpleName
        {
            get => SimpleName;
            set => SimpleName = value;
        }

        string ITttLocaleEntry<TTTMultiLocaleString>.ZhCn => zhCN;

        internal string Translation(Locale locale) => locale switch
        {
            Locale.enGB => enGB,
            Locale.ruRU => ruRU,
            Locale.deDE => deDE,
            Locale.frFR => frFR,
            Locale.zhCN => zhCN,
            Locale.esES => esES,
            _ => null
        };

        public TTTMultiLocaleString CloneEntry() => Clone();

        private LocalizedString m_LocalizedString;

        [JsonIgnore]
        public bool IsUsed = false;

        public LocalizedString LocalizedString
        {
            get
            {
                m_LocalizedString ??= new LocalizedString
                {
                    m_Key = Key,
                    m_ShouldProcess = ProcessTemplates
                };
                IsUsed = true;
                return m_LocalizedString;
            }
        }

        public TTTMultiLocaleString() { }

        public TTTMultiLocaleString(string simpleName, string text, bool shouldProcess = false, Locale locale = Locale.enGB)
        {
            ProcessTemplates = shouldProcess;
            SimpleName = simpleName;
            Key = Guid.NewGuid().ToString("N");
            SetText(locale, text);
        }

        public void SetText(Locale locale, string text)
        {
            switch (locale)
            {
                case Locale.enGB: enGB = text; break;
                case Locale.ruRU: ruRU = text; break;
                case Locale.deDE: deDE = text; break;
                case Locale.frFR: frFR = text; break;
                case Locale.zhCN: zhCN = text; break;
                case Locale.esES: esES = text; break;
                default: enGB = text; break;
            }
        }

        public LocalizationPack.StringEntry StringEntry(Locale locale = Locale.enGB)
        {
            string result = Translation(locale) ?? enGB;

            if (string.IsNullOrEmpty(result))
            {
                result = enGB;
            }

            return new LocalizationPack.StringEntry
            {
                Text = result ?? string.Empty
            };
        }

        public override string ToString()
        {
            return StringEntry(LocalizationManager.CurrentLocale).Text;
        }

        public override int GetHashCode()
        {
            return (Key ?? string.Empty).GetHashCode() ^ (enGB ?? string.Empty).GetHashCode();
        }

        public TTTMultiLocaleString Clone()
        {
            return new TTTMultiLocaleString
            {
                Key = Key,
                SimpleName = SimpleName,
                ProcessTemplates = ProcessTemplates,
                enGB = enGB,
                ruRU = ruRU,
                deDE = deDE,
                esES = esES,
                frFR = frFR,
                zhCN = zhCN
            };
        }
    }
}
