using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace VkAutoLike
{
    public sealed class Settings
    {
        public string Group = "", Chats = "";
        public bool Dark, English;
        public List<string> Posts = new List<string>();
    }

    static class Local
    {
        public static string Root = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "VKAutoLike");

        public static void Write(string name, byte[] bytes)
        {
            Directory.CreateDirectory(Root);
            string path = Path.Combine(Root, name);
            File.WriteAllBytes(path + ".tmp", bytes);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }

        public static Settings Load()
        {
            string path = Path.Combine(Root, "settings.json");
            return File.Exists(path) ? new JavaScriptSerializer().Deserialize<Settings>(
                File.ReadAllText(path)) : new Settings();
        }

        public static void Save(Settings value)
        {
            Write("settings.json", Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value)));
        }

        public static string Token(string name)
        {
            string path = Path.Combine(Root, name);
            return File.Exists(path) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)) : "";
        }

        public static void Token(string name, string value)
        {
            if (value.Length == 0) File.Delete(Path.Combine(Root, name));
            else Write(name, ProtectedData.Protect(Encoding.UTF8.GetBytes(value),
                null, DataProtectionScope.CurrentUser));
        }
    }

    static class Posts
    {
        static readonly Regex Link = new Regex(@"(?<![\w/])https?://(?:www\.|m\.)?(?:vk\.com|vk\.ru)/[^\s<>""'\[\]{}]+", RegexOptions.IgnoreCase);
        static readonly Regex Id = new Regex(@"^wall(-?[1-9][0-9]*)_([1-9][0-9]*)$", RegexOptions.IgnoreCase);

        public static IEnumerable<string> Find(string text)
        {
            foreach (Match link in Link.Matches(text))
            {
                Uri uri;
                if (!Uri.TryCreate(link.Value.TrimEnd('.', ',', ')', '!', ';'), UriKind.Absolute, out uri)) continue;
                string path = uri.AbsolutePath.Trim('/');
                if (Id.IsMatch(path)) yield return path.ToLowerInvariant();
                foreach (string part in uri.Query.TrimStart('?').Split('&'))
                {
                    if (!part.StartsWith("w=") && !part.StartsWith("z=")) continue;
                    string target = Uri.UnescapeDataString(part.Substring(2)).Split('/')[0];
                    if (Id.IsMatch(target)) yield return target.ToLowerInvariant();
                }
            }
        }

        public static bool Valid(string post) { return Id.IsMatch(post); }

        public static HashSet<long> Chats(string text, bool english = false)
        {
            var ids = new HashSet<long>();
            foreach (string part in text.Split(new[] { ' ', ',', ';', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                long id;
                if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out id) ||
                    id <= 0 || id == 2000000000L || id > int.MaxValue)
                    throw new FormatException((english ? "Invalid chat ID: " : "Неверный ID беседы: ") + part);
                ids.Add(id < 2000000000L ? 2000000000L + id : id);
                if (id < 2000000000L && id > int.MaxValue - 2000000000L)
                    throw new FormatException((english ? "Invalid chat ID: " : "Неверный ID беседы: ") + part);
            }
            return ids;
        }
    }

    sealed class VkError : Exception
    {
        public readonly string English;
        public VkError(string message, string english = null) : base(message) { English = english ?? message; }
    }

    static class Vk
    {
        public static Dictionary<string, object> Map(object value)
        {
            var map = value as Dictionary<string, object>;
            if (map == null) throw new VkError("VK вернул неожиданный ответ.", "VK returned an unexpected response.");
            return map;
        }

        public static object Get(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) ? value : null;
        }

        public static string Str(Dictionary<string, object> map, string key)
        {
            return Convert.ToString(Get(map, key), CultureInfo.InvariantCulture);
        }

        static string Encode(string value) { return Uri.EscapeDataString(value); }

        static async Task<Dictionary<string, object>> Request(Uri endpoint, string body, CancellationToken stop)
        {
            var request = (HttpWebRequest)WebRequest.Create(endpoint);
            request.AllowAutoRedirect = false;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                using (timeout.Token.Register(request.Abort))
                {
                    if (body != null)
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(body);
                        request.Method = "POST";
                        request.ContentType = "application/x-www-form-urlencoded";
                        request.ContentLength = bytes.Length;
                        using (var stream = await request.GetRequestStreamAsync())
                            await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                    }
                    using (var response = (HttpWebResponse)await request.GetResponseAsync())
                    {
                        if (response.StatusCode != HttpStatusCode.OK)
                            throw new VkError("VK вернул HTTP " + (int)response.StatusCode + ".",
                                "VK returned HTTP " + (int)response.StatusCode + ".");
                        using (var reader = new StreamReader(response.GetResponseStream()))
                            return Map(new JavaScriptSerializer().DeserializeObject(await reader.ReadToEndAsync()));
                    }
                }
            }
        }

        public static async Task<Dictionary<string, object>> Call(string method, string token, string args, CancellationToken stop)
        {
            var result = await Request(new Uri("https://api.vk.com/method/" + method),
                "v=5.199&access_token=" + Encode(token) + "&" + args, stop);
            if (result.ContainsKey("error"))
            {
                string code = Str(Map(result["error"]), "error_code");
                string reason, english;
                switch (code)
                {
                    case "14": reason = "Требуется CAPTCHA. Откройте пост в VK для ручного действия.";
                        english = "CAPTCHA required. Open the post in VK to continue manually."; break;
                    case "6": case "9": case "29": reason = "Достигнут лимит запросов VK.";
                        english = "VK request limit reached."; break;
                    case "5": case "15": case "27": case "28": reason = "Проверьте ключ и разрешения VK.";
                        english = "Check your VK token and permissions."; break;
                    default: reason = "Запрос отклонён."; english = "Request denied."; break;
                }
                throw new VkError("VK " + code + ". " + reason, "VK " + code + ". " + english);
            }
            return Map(Get(result, "response"));
        }

        public static Uri PollUri(string server, string key, string ts)
        {
            Uri uri;
            if (!Uri.TryCreate(server, UriKind.Absolute, out uri) || uri.Scheme != "https" ||
                !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !(uri.Host == "vk.com" || uri.Host.EndsWith(".vk.com", StringComparison.Ordinal) ||
                  uri.Host == "vk.ru" || uri.Host.EndsWith(".vk.ru", StringComparison.Ordinal)))
                throw new VkError("VK вернул неподдерживаемый адрес Long Poll.", "VK returned an unsupported Long Poll address.");
            var builder = new UriBuilder(uri);
            builder.Fragment = "";
            builder.Query = "act=a_check&wait=25&key=" + Encode(key) + "&ts=" + Encode(ts);
            return builder.Uri;
        }

        public static async Task Watch(string token, long group, HashSet<long> chats,
            Action connected, Action<string> post, CancellationToken stop)
        {
            var session = await Call("groups.getLongPollServer", token, "group_id=" + group, stop);
            string server = Str(session, "server"), key = Str(session, "key"), ts = Str(session, "ts");
            if (key.Length == 0 || ts.Length == 0) throw new VkError("VK не выдал сессию Long Poll.",
                "VK did not provide a Long Poll session.");
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                var result = await Request(PollUri(server, key, ts), null, stop);
                stop.ThrowIfCancellationRequested();
                if (result.ContainsKey("failed"))
                    throw new VkError("Сессия Long Poll прервана. Запустите отслеживание повторно.",
                        "The Long Poll session stopped. Start monitoring again.");
                var updates = Get(result, "updates") as object[];
                ts = Str(result, "ts");
                if (updates == null || ts.Length == 0) throw new VkError("VK вернул неожиданный ответ Long Poll.",
                    "VK returned an unexpected Long Poll response.");
                connected();
                foreach (object update in updates)
                    foreach (string found in EventPosts(update, chats)) post(found);
            }
        }

        public static IEnumerable<string> EventPosts(object value, HashSet<long> chats)
        {
            var update = Map(value);
            if (Str(update, "type") != "message_new") yield break;
            var message = Map(Get(Map(Get(update, "object")), "message"));
            long peer;
            if (!long.TryParse(Str(message, "peer_id"), out peer) || !chats.Contains(peer)) yield break;
            foreach (string post in Posts.Find(Str(message, "text"))) yield return post;
            var attachments = Get(message, "attachments") as object[];
            if (attachments == null) yield break;
            foreach (object item in attachments)
            {
                var attachment = Map(item);
                if (Str(attachment, "type") == "wall")
                {
                    var wall = Map(Get(attachment, "wall"));
                    string post = "wall" + Str(wall, "owner_id") + "_" + Str(wall, "id");
                    if (Posts.Valid(post)) yield return post;
                }
                if (Str(attachment, "type") == "link")
                    foreach (string post in Posts.Find(Str(Map(Get(attachment, "link")), "url"))) yield return post;
            }
        }
    }
}
