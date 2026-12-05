using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bonobo.Git.Server.Test.EdgeTests
{
    /// <summary>
    /// Headless Microsoft Edge driven through the DevTools protocol.  No driver program and no
    /// packages to keep in step with the browser: the installed Edge is all it needs.
    /// </summary>
    public sealed class EdgeBrowser : IDisposable
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

        private readonly Process _process;
        private readonly ClientWebSocket _socket = new ClientWebSocket();
        private int _lastId;

        public static string FindEdge()
        {
            return new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
                .Select(f => System.IO.Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe"))
                .FirstOrDefault(File.Exists);
        }

        /// <param name="profile">The user data folder.  Using it again keeps persistent cookies.</param>
        public EdgeBrowser(string profile)
        {
            // Edge writes the port it chose (and the browser's own endpoint) to this file.
            var portFile = System.IO.Path.Combine(profile, "DevToolsActivePort");
            File.Delete(portFile);
            _process = Process.Start(new ProcessStartInfo
            {
                FileName = FindEdge(),
                Arguments = "--headless=new --remote-debugging-port=0 --no-first-run --no-default-browser-check --disable-extensions --disable-sync --disable-features=msImplicitSignin --lang=en-US " +
                            "--user-data-dir=\"" + profile + "\" about:blank",
                UseShellExecute = false
            });
            var page = WaitForPage(portFile);
            _socket.ConnectAsync(new Uri(page), CancellationToken.None).GetAwaiter().GetResult();
            Call("Page.enable");
            Call("Emulation.setFocusEmulationEnabled", new { enabled = true });
            SetViewport(1400, 1000);
        }

        private static string WaitForPage(string portFile)
        {
            var deadline = DateTime.UtcNow + DefaultTimeout;
            while (true)
            {
                try
                {
                    var port = File.ReadAllLines(portFile)[0];
                    using (var client = new WebClient())
                    {
                        var page = JArray.Parse(client.DownloadString("http://127.0.0.1:" + port + "/json"))
                            .First(t => (string)t["type"] == "page");
                        return (string)page["webSocketDebuggerUrl"];
                    }
                }
                catch (Exception e) when (e is IOException || e is WebException || e is IndexOutOfRangeException || e is InvalidOperationException)
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        throw new TimeoutException("Edge didn't start with remote debugging", e);
                    }
                    Thread.Sleep(100);
                }
            }
        }

        public void SetViewport(int width, int height)
        {
            Call("Emulation.setDeviceMetricsOverride", new { width, height, deviceScaleFactor = 1, mobile = false });
        }

        /// <summary>What the operating system prefers: "dark" or "light".</summary>
        public void SetColorSchemePreference(string scheme)
        {
            Call("Emulation.setEmulatedMedia", new { features = new[] { new { name = "prefers-color-scheme", value = scheme } } });
        }

        public void ClearSiteData(string origin)
        {
            Call("Network.clearBrowserCookies");
            Call("Storage.clearDataForOrigin", new { origin, storageTypes = "local_storage,cookies" });
        }

        public JObject Call(string method, object parameters = null)
        {
            var id = ++_lastId;
            var request = JsonConvert.SerializeObject(new { id, method, @params = parameters ?? new { } });
            using (var timeout = new CancellationTokenSource(DefaultTimeout))
            {
                _socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(request)), WebSocketMessageType.Text, true, timeout.Token)
                    .GetAwaiter().GetResult();
                while (true)
                {
                    var message = Receive(timeout.Token);
                    if ((int?)message["id"] != id)
                    {
                        continue;   // an event, or a late answer
                    }
                    if (message["error"] != null)
                    {
                        throw new InvalidOperationException(method + ": " + message["error"]);
                    }
                    return (JObject)message["result"];
                }
            }
        }

        private JObject Receive(CancellationToken cancel)
        {
            var buffer = new ArraySegment<byte>(new byte[64 * 1024]);
            using (var data = new MemoryStream())
            {
                WebSocketReceiveResult part;
                do
                {
                    part = _socket.ReceiveAsync(buffer, cancel).GetAwaiter().GetResult();
                    data.Write(buffer.Array, 0, part.Count);
                }
                while (!part.EndOfMessage);
                return JObject.Parse(Encoding.UTF8.GetString(data.ToArray()));
            }
        }

        /// <summary>Evaluates JavaScript (promises are awaited) and returns its value.</summary>
        public T Eval<T>(string expression)
        {
            var result = Call("Runtime.evaluate", new { expression, awaitPromise = true, returnByValue = true });
            if (result["exceptionDetails"] != null)
            {
                throw new InvalidOperationException("JavaScript failed: " + expression + Environment.NewLine + result["exceptionDetails"]);
            }
            var value = result["result"]["value"];
            return value == null ? default(T) : value.ToObject<T>();
        }

        public void Run(string script)
        {
            Eval<object>("(() => {" + script + "})()");
        }

        public static string Js(object value)
        {
            return JsonConvert.SerializeObject(value);
        }

        public bool Exists(string selector)
        {
            return Eval<bool>("!!document.querySelector(" + Js(selector) + ")");
        }

        /// <summary>The trimmed texts of all matching elements.</summary>
        public List<string> Texts(string selector)
        {
            return Eval<List<string>>("Array.from(document.querySelectorAll(" + Js(selector) + ")).map(e => e.textContent.trim())");
        }

        public string Text(string selector)
        {
            return Eval<string>(Find(selector) + ".textContent.trim()");
        }

        /// <summary>A DOM property of the first matching element, e.g. value, checked or href.</summary>
        public T Property<T>(string selector, string property)
        {
            return Eval<T>(Find(selector) + "[" + Js(property) + "]");
        }

        private static string Find(string selector)
        {
            return "(document.querySelector(" + Js(selector) + ") || (() => { throw new Error('No ' + " + Js(selector) + " + ' on ' + location.href); })())";
        }

        public string Path
        {
            get { return Eval<string>("location.pathname"); }
        }

        public void Navigate(string url)
        {
            var result = Call("Page.navigate", new { url });
            if (result["errorText"] != null)
            {
                throw new InvalidOperationException(url + ": " + result["errorText"]);
            }
            // The frame may still show the previous page when navigate returns.
            var loader = (string)result["loaderId"];
            WaitUntil(() => loader == null || (string)Call("Page.getFrameTree")["frameTree"]["frame"]["loaderId"] == loader, "navigation to " + url);
            WaitFor("document.readyState === 'complete'");
        }

        /// <summary>Does something that loads another page (or the same one again) and waits for it.</summary>
        public void AndWaitForPage(Action action)
        {
            Run("window.__previousPage = true;");
            action();
            WaitFor("!window.__previousPage && document.readyState === 'complete'");
        }

        public void WaitFor(string condition)
        {
            WaitUntil(() => Eval<bool>("!!(" + condition + ")"), condition);
        }

        private void WaitUntil(Func<bool> condition, string description)
        {
            var deadline = DateTime.UtcNow + DefaultTimeout;
            Exception last = null;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    if (condition())
                    {
                        return;
                    }
                }
                catch (InvalidOperationException e)
                {
                    last = e;   // e.g. the page was replaced while the script ran
                }
                Thread.Sleep(100);
            }
            throw new TimeoutException("Waited in vain for: " + description + " on " + Eval<string>("location.href"), last);
        }

        public void Click(string selector)
        {
            Run(Find(selector) + ".click();");
        }

        /// <summary>Replaces the text of a field the way typing does, so validation scripts notice.</summary>
        public void Type(string selector, string text)
        {
            Run("var e = " + Find(selector) + "; e.focus(); e.select();");
            if (string.IsNullOrEmpty(text))
            {
                Run("var e = " + Find(selector) + "; e.value = ''; e.dispatchEvent(new Event('input', {bubbles: true}));");
            }
            else
            {
                Call("Input.insertText", new { text });
            }
        }

        /// <summary>Presses a key on whatever has the focus, as a keyboard does (e.g. "Escape", 27).</summary>
        public void Press(string key, int keyCode)
        {
            Call("Input.dispatchKeyEvent", new { type = "rawKeyDown", key, code = key, windowsVirtualKeyCode = keyCode });
            Call("Input.dispatchKeyEvent", new { type = "keyUp", key, code = key, windowsVirtualKeyCode = keyCode });
        }

        public void SetChecked(string selector, bool value)
        {
            Run("var e = " + Find(selector) + "; if (e.checked !== " + Js(value) + ") { e.click(); }");
        }

        public void SetAllChecked(string selector, bool value)
        {
            Run("document.querySelectorAll(" + Js(selector) + ").forEach(e => { if (e.checked !== " + Js(value) + ") { e.click(); } });");
        }

        public void Select(string selector, string value)
        {
            Run("var e = " + Find(selector) + "; e.value = " + Js(value) + "; if (e.value !== " + Js(value) + ") { throw new Error('No such option'); }" +
                "e.dispatchEvent(new Event('change', {bubbles: true}));");
        }

        public void SelectByText(string selector, string text)
        {
            Run("var e = " + Find(selector) + "; var o = Array.from(e.options).find(x => x.text.trim() === " + Js(text) + ");" +
                "if (!o) { throw new Error('No option ' + " + Js(text) + "); } e.value = o.value; e.dispatchEvent(new Event('change', {bubbles: true}));");
        }

        public void Screenshot(string file)
        {
            File.WriteAllBytes(file, Convert.FromBase64String((string)Call("Page.captureScreenshot", new { format = "png" })["data"]));
        }

        public void Dispose()
        {
            try
            {
                // A proper close, so persistent cookies are written to the profile.
                Call("Browser.close");
            }
            catch (Exception e) when (e is WebSocketException || e is OperationCanceledException || e is InvalidOperationException || e is JsonException)
            {
                // The connection may go before the answer arrives.
            }
            _socket.Dispose();
            if (!_process.WaitForExit(10000))
            {
                _process.Kill();
                _process.WaitForExit();
            }
            _process.Dispose();
        }
    }
}
