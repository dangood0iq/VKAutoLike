using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VkAutoLike
{
    static class Tests
    {
        static int count;

        static void Assert(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            count++;
        }

        static void Rejected<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { Assert(true, name); return; }
            throw new Exception(name);
        }

        [STAThread]
        static void Main()
        {
            var peers = Posts.Chats("4, 2000000004\n7");
            Assert(peers.SetEquals(new long[] { 2000000004, 2000000007 }), "Normalize chat IDs");
            Rejected<FormatException>(() => Posts.Chats("2147483648"), "Reject out-of-range peer");
            Rejected<FormatException>(() => Posts.Chats("2000000000"), "Reject zero local chat");
            Assert(Posts.Find("https://m.vk.com/WALL-1_2), https://vk.ru/foo?w=wall%2D1_2").Distinct()
                .SequenceEqual(new[] { "wall-1_2" }), "Canonical links");
            Assert(!Posts.Find("https://vk.com.evil.test/wall-1_2 https://evil.test/https://vk.com/wall-1_2").Any(), "Ignore lookalike domains");
            var update = new JavaScriptSerializer().DeserializeObject(
                @"{""type"":""message_new"",""object"":{""message"":{""peer_id"":2000000004,""text"":""https://vk.com/wall-1_2"",""attachments"":[{""type"":""wall"",""wall"":{""owner_id"":-1,""id"":3}}]}}}");
            Assert(Vk.EventPosts(update, peers).SequenceEqual(new[] { "wall-1_2", "wall-1_3" }), "Read message and wall attachment");
            Assert(!Vk.EventPosts(update, Posts.Chats("9")).Any(), "Filter chat");
            Assert(Vk.PollUri("https://lp.vk.com/path", "a&b", "123").Query.Contains("key=a%26b"), "Encode Long Poll key");
            Rejected<VkError>(() => Vk.PollUri("https://vk.com.evil.test/", "key", "0"), "Reject foreign server");
            Rejected<VkError>(() => Vk.PollUri("http://lp.vk.com/", "key", "0"), "Require HTTPS");

            Local.Root = Path.Combine(Path.GetTempPath(), "VKAutoLike-tests-" + Guid.NewGuid());
            try
            {
                var settings = new Settings { Dark = true, Chats = "4", Posts = new List<string> { "wall-1_2" } };
                Local.Save(settings);
                settings.Chats = "7";
                Local.Save(settings);
                var restored = Local.Load();
                Assert(restored.Dark && restored.Chats == "7" && restored.Posts.Single() == "wall-1_2", "Restore settings and queue");
                Local.Token("test.dpapi", "sample-token");
                Assert(Local.Token("test.dpapi") == "sample-token", "Read DPAPI token");
                Assert(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(Local.Root, "test.dpapi")))
                    .Contains("sample-token"), "Token is not plaintext");
                Local.Token("test.dpapi", "");
                Assert(Local.Token("test.dpapi") == "", "Delete token");
                using (var app = new App())
                {
                    app.Show();
                    Application.DoEvents();
                    Assert(app.IsHandleCreated && app.Visible && app.Text == "VK AutoLike", "Open desktop window");
                    Descendants(app).OfType<Button>().Single(button => button.Text == "English").PerformClick();
                    Assert(Local.Load().English && Descendants(app).OfType<Button>().Any(button => button.Text == "Add links"),
                        "Switch to English and save language");
                    Descendants(app).OfType<Button>().Single(button => button.Text == "Русский").PerformClick();
                    Assert(!Local.Load().English && Descendants(app).OfType<Button>().Any(button => button.Text == "Добавить ссылки"),
                        "Switch back to Russian");
                    app.Close();
                }
            }
            finally { if (Directory.Exists(Local.Root)) Directory.Delete(Local.Root, true); }
            Console.WriteLine("{0} tests passed.", count);
        }

        static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control descendant in Descendants(child)) yield return descendant;
            }
        }
    }
}
