using System;
using System.Collections.Generic;
using System.Globalization;

namespace LoadView
{
    // Interface language. System follows the Windows display language when LoadView has it and
    // falls back to English otherwise.
    internal enum UiLanguage { System, English, Czech, Spanish, German, French, Italian }

    // Language of the weekday under the date - a separate setting on purpose. The numeric date is
    // fixed (dd.MM.yyyy), so the weekday is the one word that followed Windows' regional format,
    // and someone on a Czech Windows may well want it in English.
    internal enum DayLanguage { System, App, English, Czech, Spanish, German, French, Italian }

    // The English text is the key. A missing translation therefore falls back to readable English
    // rather than to an identifier, and the source keeps reading like the interface it produces.
    // The tables themselves live in Lang.<language>.cs.
    internal static partial class Lang
    {
        private static Dictionary<string, string> _table = new Dictionary<string, string>();
        private static string _code = "en";
        private static UiLanguage _applied = UiLanguage.English;
        private static bool _everApplied;

        // Test hook: when set, every lookup that has no translation in the active table is recorded.
        public static HashSet<string> Misses = null;

        public static string Code { get { return _code; } }

        // True when the given setting would select a different table than the one in use.
        public static bool NeedsApply(UiLanguage l)
        {
            return !_everApplied || l != _applied;
        }

        public static void Apply(UiLanguage l)
        {
            string code = CodeFor(l);
            Dictionary<string, string> t = new Dictionary<string, string>(StringComparer.Ordinal);
            switch (code)
            {
                case "cs": LoadCzech(t); break;
                case "es": LoadSpanish(t); break;
                case "de": LoadGerman(t); break;
                case "fr": LoadFrench(t); break;
                case "it": LoadItalian(t); break;
            }
            _table = t;           // a reference swap: a paint on another thread sees old or new, whole
            _code = code;
            _applied = l;
            _everApplied = true;
        }

        public static string T(string english)
        {
            if (string.IsNullOrEmpty(english)) return english;
            string s;
            if (_table.TryGetValue(english, out s)) return s;
            if (Misses != null && _code != "en") lock (Misses) Misses.Add(english);
            return english;
        }

        public static string F(string english, params object[] args)
        {
            return string.Format(CultureInfo.InvariantCulture, T(english), args);
        }

        // The English text and its translation in every language LoadView speaks, whichever is in use:
        // for telling one of LoadView's own labels from a program merely named the same.
        public static List<string> AllForms(string english)
        {
            List<string> all = new List<string>();
            all.Add(english);
            for (int i = 0; i < 5; i++)
            {
                Dictionary<string, string> t = new Dictionary<string, string>(StringComparer.Ordinal);
                if (i == 0) LoadCzech(t); else if (i == 1) LoadSpanish(t); else if (i == 2) LoadGerman(t);
                else if (i == 3) LoadFrench(t); else LoadItalian(t);
                string s;
                if (t.TryGetValue(english, out s) && !all.Contains(s)) all.Add(s);
            }
            return all;
        }

        private static readonly string[] Supported = { "en", "cs", "es", "de", "fr", "it" };

        public static string CodeFor(UiLanguage l)
        {
            switch (l)
            {
                case UiLanguage.English: return "en";
                case UiLanguage.Czech: return "cs";
                case UiLanguage.Spanish: return "es";
                case UiLanguage.German: return "de";
                case UiLanguage.French: return "fr";
                case UiLanguage.Italian: return "it";
            }
            return SystemCode();
        }

        // The Windows display language, if it is one LoadView speaks; English otherwise.
        public static string SystemCode()
        {
            string two = "en";
            try { two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant(); }
            catch { }
            return Array.IndexOf(Supported, two) >= 0 ? two : "en";
        }

        public static CultureInfo DayCulture(DayLanguage d)
        {
            switch (d)
            {
                case DayLanguage.System: return CultureInfo.CurrentCulture;
                case DayLanguage.App: return CultureForCode(_code);
                case DayLanguage.English: return CultureForCode("en");
                case DayLanguage.Czech: return CultureForCode("cs");
                case DayLanguage.Spanish: return CultureForCode("es");
                case DayLanguage.German: return CultureForCode("de");
                case DayLanguage.French: return CultureForCode("fr");
                case DayLanguage.Italian: return CultureForCode("it");
            }
            return CultureInfo.CurrentCulture;
        }

        private static readonly Dictionary<string, CultureInfo> _cultures = new Dictionary<string, CultureInfo>();

        private static CultureInfo CultureForCode(string code)
        {
            lock (_cultures)
            {
                CultureInfo c;
                if (_cultures.TryGetValue(code, out c)) return c;
                string name = "en-US";
                if (code == "cs") name = "cs-CZ";
                else if (code == "es") name = "es-ES";
                else if (code == "de") name = "de-DE";
                else if (code == "fr") name = "fr-FR";
                else if (code == "it") name = "it-IT";
                try { c = CultureInfo.GetCultureInfo(name); }
                catch { c = CultureInfo.InvariantCulture; }
                _cultures[code] = c;
                return c;
            }
        }

        // ini values
        public static UiLanguage ParseUi(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "en": return UiLanguage.English;
                case "cs": return UiLanguage.Czech;
                case "es": return UiLanguage.Spanish;
                case "de": return UiLanguage.German;
                case "fr": return UiLanguage.French;
                case "it": return UiLanguage.Italian;
            }
            return UiLanguage.System;
        }

        public static string UiName(UiLanguage l)
        {
            return l == UiLanguage.System ? "system" : CodeFor(l);
        }

        public static DayLanguage ParseDay(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "app": return DayLanguage.App;
                case "en": return DayLanguage.English;
                case "cs": return DayLanguage.Czech;
                case "es": return DayLanguage.Spanish;
                case "de": return DayLanguage.German;
                case "fr": return DayLanguage.French;
                case "it": return DayLanguage.Italian;
            }
            return DayLanguage.System;
        }

        public static string DayName(DayLanguage d)
        {
            switch (d)
            {
                case DayLanguage.App: return "app";
                case DayLanguage.English: return "en";
                case DayLanguage.Czech: return "cs";
                case DayLanguage.Spanish: return "es";
                case DayLanguage.German: return "de";
                case DayLanguage.French: return "fr";
                case DayLanguage.Italian: return "it";
            }
            return "system";
        }
    }
}
