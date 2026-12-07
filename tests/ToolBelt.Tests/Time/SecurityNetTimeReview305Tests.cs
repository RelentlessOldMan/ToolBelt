using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using ToolBelt.Net;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Time
{
    /// <summary>Round 305 review regressions (security, net, time, twentieth pass): each failed on the code before its fix.</summary>
    public sealed class SecurityNetTimeReview305Tests
    {
        // ---- HttpDownload ----

        private sealed class RawServer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            public string Url { get; }

            public RawServer(Func<string, NetworkStream, Task> handler)
            {
                _listener.Start();
                Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/file";
                _ = Task.Run(async () =>
                {
                    while (true)
                    {
                        TcpClient c;
                        try { c = await _listener.AcceptTcpClientAsync(); } catch { break; }
                        _ = Task.Run(async () =>
                        {
                            using (c)
                            {
                                try
                                {
                                    NetworkStream ns = c.GetStream();
                                    var head = new StringBuilder();
                                    int b;
                                    while ((b = ns.ReadByte()) >= 0)
                                    {
                                        head.Append((char)b);
                                        if (head.Length >= 4 && head.ToString(head.Length - 4, 4) == "\r\n\r\n") break;
                                    }
                                    await handler(head.ToString(), ns);
                                }
                                catch { }
                            }
                        });
                    }
                });
            }

            public void Dispose() { try { _listener.Stop(); } catch { } }
        }

        private static Task Respond(NetworkStream ns, string statusLine, byte[] body, params string[] headers)
        {
            var sb = new StringBuilder("HTTP/1.1 " + statusLine + "\r\nConnection: close\r\n");
            foreach (string h in headers) sb.Append(h).Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n\r\n");
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            ns.Write(head, 0, head.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
            return Task.CompletedTask;
        }

        private static byte[] Bytes(int from, int count)
        {
            var b = new byte[count];
            for (int i = 0; i < count; i++) b[i] = (byte)('a' + (from + i) % 26);
            return b;
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb305-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // The Content-Range unit was never checked, so "items 10-19/20" was taken as bytes 10-19: appended to the partial
        // file and reported a success (resumed, 20 bytes), and "items 0-19/20" was taken as the whole file.
        public void HttpDownload_RangeInAnotherUnit_IsRefused()
        {
            string dir = TempDir();
            try
            {
                using (var server = new RawServer((head, ns) =>
                    head.IndexOf("\r\nRange:", StringComparison.OrdinalIgnoreCase) >= 0
                        ? Respond(ns, "206 Partial Content", Bytes(10, 10), "Content-Range: items 10-19/20")
                        : Respond(ns, "206 Partial Content", Bytes(0, 20), "Content-Range: items 0-19/20")))
                {
                    var options = new HttpDownloadOptions { MaxAttempts = 1, Resume = true };
                    string resumed = Path.Combine(dir, "resumed.bin");
                    File.WriteAllBytes(resumed + ".part", Bytes(0, 10));
                    var ex = Check.Throws<HttpDownloadException>(() => HttpDownload.ToFileAsync(server.Url, resumed, options).GetAwaiter().GetResult());
                    Check.True(ex.Message.IndexOf("items", StringComparison.Ordinal) >= 0, ex.Message);
                    Check.False(File.Exists(resumed), "the destination was written");
                    Check.False(File.Exists(resumed + ".part"), "the partial file was kept");

                    string fresh = Path.Combine(dir, "fresh.bin");
                    Check.Throws<HttpDownloadException>(() => HttpDownload.ToFileAsync(server.Url, fresh, new HttpDownloadOptions { MaxAttempts = 1 }).GetAwaiter().GetResult());
                    Check.False(File.Exists(fresh), "the destination was written");
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // A malformed Content-Range ("bytes 10-29/20", past the stated size) reads as none, so the refusal said the 206
        // had no Content-Range, sending whoever read it to look for a missing header.
        public void HttpDownload_MalformedContentRange_IsNotReportedAsMissing()
        {
            string dir = TempDir();
            try
            {
                using (var server = new RawServer((head, ns) => Respond(ns, "206 Partial Content", Bytes(10, 20), "Content-Range: bytes 10-29/20")))
                {
                    string path = Path.Combine(dir, "f.bin");
                    File.WriteAllBytes(path + ".part", Bytes(0, 10));
                    var ex = Check.Throws<HttpDownloadException>(() => HttpDownload.ToFileAsync(server.Url, path, new HttpDownloadOptions { MaxAttempts = 1, Resume = true }).GetAwaiter().GetResult());
                    Check.True(ex.Message.IndexOf("no valid Content-Range", StringComparison.Ordinal) >= 0, ex.Message);
                    ex = Check.Throws<HttpDownloadException>(() => HttpDownload.ToFileAsync(server.Url, Path.Combine(dir, "g.bin"), new HttpDownloadOptions { MaxAttempts = 1 }).GetAwaiter().GetResult());
                    Check.True(ex.Message.IndexOf("no valid Content-Range", StringComparison.Ordinal) >= 0, ex.Message);
                }
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
