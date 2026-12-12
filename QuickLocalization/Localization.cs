using System.Collections.Generic;
using Kingmaker.Localization;
using Kingmaker.Localization.Shared;
using Newtonsoft.Json;
using QuickLocalization.Core;

namespace QuickLocalization;

public class MultiLocalizationPack
{
    internal readonly Dictionary<string, MultiLocaleString> Strings = new Dictionary<string, MultiLocaleString>();

    internal void AddStrings(List<MultiLocaleString> strings)
    {
        if (strings == null) return;
        foreach (MultiLocaleString @string in strings)
        {
            if (@string == null || string.IsNullOrEmpty(@string.Key)) continue;
            Strings[@string.Key] = @string;
        }
    }

    internal LocalizationPack GetCurrentPack()
    {
        LocalizationPack localizationPack = new LocalizationPack
        {
            Locale = LocalizationManager.CurrentPack != null
                ? LocalizationManager.CurrentPack.Locale
                : LocalizationManager.CurrentLocale,
            m_Strings = new Dictionary<string, LocalizationPack.StringEntry>()
        };

        WriteTo(localizationPack);
        return localizationPack;
    }

    internal void WriteTo(LocalizationPack targetPack, IDictionary<string, string> loadedTextsByKey = null)
    {
        if (targetPack == null) return;
        if (targetPack.m_Strings == null)
        {
            targetPack.m_Strings = new Dictionary<string, LocalizationPack.StringEntry>();
        }

        Locale locale = targetPack.Locale;
        foreach (KeyValuePair<string, MultiLocaleString> pair in Strings)
        {
            var entry = pair.Value.StringEntry(locale);
            targetPack.m_Strings[pair.Key] = entry;
            if (loadedTextsByKey != null)
            {
                loadedTextsByKey[pair.Key] = entry.Text ?? string.Empty;
            }
        }
    }
}

[JsonObject(MemberSerialization.OptIn)]
public class MultiLocaleString : IStandardLocaleEntry
{
    [JsonProperty] public string Key = "";
    [JsonProperty] public bool ProcessTemplates = true;
    [JsonProperty] public string enGB = "";
    [JsonProperty] public string ruRU = "";
    [JsonProperty] public string deDE = "";
    [JsonProperty] public string frFR = "";
    [JsonProperty] public string zhCN = "";
    [JsonProperty] public string esES = "";

    string IStandardLocaleEntry.Key
    {
        get => Key;
        set => Key = value;
    }

    private LocalizedString m_LocalizedString;

    internal LocalizedString LocalizedString
    {
        get
        {
            if (m_LocalizedString == null)
            {
                m_LocalizedString = new LocalizedString
                {
                    m_Key = Key,
                    m_ShouldProcess = ProcessTemplates
                };
            }

            return m_LocalizedString;
        }
    }

    internal string Translation(Locale locale)
    {
        return locale switch
        {
            Locale.enGB => enGB,
            Locale.ruRU => ruRU,
            Locale.deDE => deDE,
            Locale.frFR => frFR,
            Locale.zhCN => zhCN,
            Locale.esES => esES,
            _ => null
        };
    }

    public string GetRawText(Locale locale = Locale.enGB)
    {
        string text = Translation(locale);
        return string.IsNullOrEmpty(text) ? enGB : text;
    }

    internal LocalizationPack.StringEntry StringEntry(Locale locale = Locale.enGB)
    {
        return new LocalizationPack.StringEntry
        {
            Text = GetRawText(locale) ?? string.Empty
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
}
