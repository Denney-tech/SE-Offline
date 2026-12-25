using System.Text;

namespace SEOffline
{
    /// <summary>A string as JSON writes it, quotes included: every character JSON doesn't take raw is escaped. Null is "".</summary>
    public static class JsonText
    {
        public static string Str(string s)
        {
            var o = new StringBuilder("\"");
            foreach (char c in s ?? "")
                switch (c)
                {
                    case '"': o.Append("\\\""); break;
                    case '\\': o.Append("\\\\"); break;
                    case '\n': o.Append("\\n"); break;
                    case '\r': o.Append("\\r"); break;
                    case '\t': o.Append("\\t"); break;
                    default: o.Append(c < ' ' ? "\\u" + ((int)c).ToString("x4") : c.ToString()); break;
                }
            return o.Append('"').ToString();
        }
    }
}
