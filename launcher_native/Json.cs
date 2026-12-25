using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TbaLauncher
{
    internal static class Json
    {
        private static readonly JavaScriptSerializer Ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static Dictionary<string, object> ParseObject(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var obj = Ser.DeserializeObject(text) as Dictionary<string, object>;
            return obj;
        }

        public static object ParseAny(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return Ser.DeserializeObject(text); } catch { return null; }
        }

        public static Dictionary<string, object> LoadObject(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return ParseObject(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Save(string path, object data)
        {
            var text = Ser.Serialize(data);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
            return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";
        }

        public static long Long(Dictionary<string, object> d, string key, long fallback = 0)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback = false)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToBoolean(v); }
            catch { return fallback; }
        }

        public static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as Dictionary<string, object>;
        }

        public static object[] Arr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return null;
            return v as object[];
        }

        public static List<string> Strings(Dictionary<string, object> d, string key)
        {
            var result = new List<string>();
            var arr = Arr(d, key);
            if (arr == null) return result;
            foreach (var item in arr)
            {
                var s = Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(s)) result.Add(s.Trim());
            }
            return result;
        }
    }
}
