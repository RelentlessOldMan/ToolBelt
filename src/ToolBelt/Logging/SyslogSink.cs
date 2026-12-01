// ToolBelt drop-in — also copy Logging/Log.cs.
using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ToolBelt.Logging
{
    /// <summary>Syslog facilities (RFC 5424 §6.2.1).</summary>
    public enum SyslogFacility
    {
        Kernel = 0, User = 1, Mail = 2, Daemon = 3, Auth = 4, Syslog = 5, Lpr = 6, News = 7,
        Uucp = 8, Cron = 9, AuthPriv = 10, Ftp = 11,
        Local0 = 16, Local1 = 17, Local2 = 18, Local3 = 19, Local4 = 20, Local5 = 21, Local6 = 22, Local7 = 23,
    }

    /// <summary>How <see cref="SyslogSink"/> delivers messages.</summary>
    public enum SyslogTransport
    {
        /// <summary>UDP datagrams (port 514): fire-and-forget, may be lost; messages are capped at 2048 bytes.</summary>
        Udp,

        /// <summary>
        /// TCP with RFC 6587 octet-counting framing (port 601 / 514): reliable while connected, reconnects on failure.
        /// A connect waits at most <see cref="SyslogSink.ConnectTimeout"/>; after a failed connect, further attempts
        /// back off (1 s doubling to 60 s) and events in between count as failed sends without touching the network.
        /// </summary>
        Tcp,
    }

    /// <summary>
    /// Sends log events to a syslog collector (rsyslog, syslog-ng, Graylog, Splunk, a NAS) in RFC 5424 format:
    /// <c>&lt;PRI&gt;1 TIMESTAMP HOST APP PROCID MSGID - MESSAGE</c>, with the category as MSGID, the level mapped to a
    /// severity, and the exception appended to the message. Delivery failures are swallowed (and counted in
    /// <see cref="FailedSends"/>) — logging must never take the application down. <see cref="Format"/> is public and
    /// pure, so the wire format can be tested without a network.
    /// </summary>
    public sealed class SyslogSink : ILogSink
    {
        private const int UdpMaxBytes = 2048;
        private readonly string _host;
        private readonly int _port;
        private readonly SyslogTransport _transport;
        private readonly SyslogFacility _facility;
        private readonly string _hostName, _appName, _procId;
        private readonly object _gate = new object();
        private UdpClient? _udp;
        private IPEndPoint? _udpTarget;
        private long _udpRefreshAt;       // Stopwatch timestamp after which the UDP host is resolved again
        private TcpClient? _tcp;
        private NetworkStream? _tcpStream;
        private bool _disposed;
        // Read and written outside the gate: Dispose closes the socket an Emit is blocked on (a connect, a full send buffer)
        // instead of waiting behind it, for up to the connect timeout or the send timeout.
        private volatile bool _closing;
        private volatile TcpClient? _inUse;
        private long _failed;
        private long _retryAtTimestamp;   // Stopwatch timestamp before which no reconnect is attempted
        private TimeSpan _backoff;
        private TimeSpan _connectTimeout = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan MinBackoff = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

        public SyslogSink(string host, int port = 514, SyslogTransport transport = SyslogTransport.Udp,
            SyslogFacility facility = SyslogFacility.Local0, string? appName = null)
        {
            _host = string.IsNullOrWhiteSpace(host) ? throw new ArgumentException("Host is required.", nameof(host)) : host;
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be 1–65535.");
            _port = port;
            // An undefined value was sent over TCP (anything not Udp was).
            if (transport != SyslogTransport.Udp && transport != SyslogTransport.Tcp)
                throw new ArgumentOutOfRangeException(nameof(transport), transport, "Unknown transport.");
            _transport = transport;
            _facility = CheckFacility(facility, nameof(facility));
            _hostName = Token(Environment.MachineName, 255);
            _appName = Token(appName ?? AppDomain.CurrentDomain.FriendlyName, 48);
            _procId = Token(System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture), 128);
        }

        /// <summary>
        /// The longest a TCP connect may take (default 3 s). The connect runs on the logging thread, under the sink's
        /// lock, so keep it short.
        /// </summary>
        public TimeSpan ConnectTimeout
        {
            get { lock (_gate) return _connectTimeout; }
            set
            {
                if (value <= TimeSpan.Zero || value.TotalMilliseconds > int.MaxValue)
                    throw new ArgumentOutOfRangeException(nameof(value), value, "Connect timeout must be positive and at most int.MaxValue ms.");
                lock (_gate) _connectTimeout = value;
            }
        }

        /// <summary>Messages that could not be delivered.</summary>
        public long FailedSends => System.Threading.Interlocked.Read(ref _failed);

        public void Emit(LogEvent logEvent)
        {
            if (logEvent is null) throw new ArgumentNullException(nameof(logEvent));   // every sink does the same
            string line = Format(logEvent, _facility, _hostName, _appName, _procId);
            byte[] payload = Encoding.UTF8.GetBytes(line);
            lock (_gate)
            {
                // Throws after Dispose, as the other sinks do (it used to return silently).
                if (_disposed) throw new ObjectDisposedException(nameof(SyslogSink));
                try
                {
                    if (_transport == SyslogTransport.Udp) SendUdp(payload);
                    else SendTcp(payload);
                }
                // ArgumentException too: a host name over 255 characters threw out of the resolve and the connect.
                // And anything once Dispose has begun: on .NET Framework a connect raced by the socket's disposal can fail
                // with NullReferenceException or InvalidOperationException, which escaped Emit.
                catch (Exception ex) when (ex is SocketException || ex is System.IO.IOException || ex is ObjectDisposedException || ex is ArgumentException || _closing)
                {
                    System.Threading.Interlocked.Increment(ref _failed);
                    ResetTcp();
                    // A collector that stopped reading cost every emit the send timeout under the lock, with no back-off.
                    if (IsTimeout(ex)) BackOff();
                }
            }
        }

        private void SendUdp(byte[] payload)
        {
            // Resolved once a minute rather than per event (a slow or failing DNS lookup on every log call), with the
            // TCP back-off after a failed lookup.
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_udpTarget == null || now >= _udpRefreshAt)
            {
                if (now < _retryAtTimestamp) throw new SocketException((int)SocketError.TryAgain);
                IPEndPoint? target = null;
                try { target = ResolveUdp(); }
                catch
                {
                    _backoff = _backoff == TimeSpan.Zero ? MinBackoff : TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, MaxBackoff.Ticks));
                    _retryAtTimestamp = now + (long)(_backoff.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
                    if (_udpTarget == null) throw;
                    // Keep the last good address and look again when the back-off ends. Falling through reset the
                    // back-off, so it never grew past the first step.
                    _udpRefreshAt = _retryAtTimestamp;
                }
                if (target != null)
                {
                    _backoff = TimeSpan.Zero;
                    if (_udp != null && _udpTarget != null && _udpTarget.AddressFamily != target.AddressFamily)
                    {
                        _udp.Dispose();
                        _udp = null;
                    }
                    _udpTarget = target;
                    _udpRefreshAt = now + 60 * System.Diagnostics.Stopwatch.Frequency;
                }
            }
            _udp ??= new UdpClient(_udpTarget!.AddressFamily);                    // set above, or kept from before
            int length = payload.Length;
            if (length > UdpMaxBytes)
            {
                length = UdpMaxBytes;
                while (length > 0 && (payload[length] & 0xC0) == 0x80) length--;      // don't split a UTF-8 sequence
            }
            _udp.Send(payload, length, _udpTarget);
        }

        private IPEndPoint ResolveUdp()
        {
            if (IPAddress.TryParse(_host, out IPAddress? literal)) return new IPEndPoint(literal, _port);
            IPAddress[] addresses = Dns.GetHostAddresses(_host);
            if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            foreach (IPAddress a in addresses)                                    // IPv4 first, as UdpClient() sent before
                if (a.AddressFamily == AddressFamily.InterNetwork) return new IPEndPoint(a, _port);
            return new IPEndPoint(addresses[0], _port);
        }

        private void SendTcp(byte[] payload)
        {
            // Retry once only when an existing connection went stale; a fresh connect that fails won't do better
            // straight away (and a refused connect can take seconds on Windows).
            bool hadConnection = _tcpStream != null;
            for (int attempt = 0; attempt < (hadConnection ? 2 : 1); attempt++)
            {
                try
                {
                    if (_tcpStream == null) Connect();
                    var stream = _tcpStream!;
                    byte[] prefix = Encoding.ASCII.GetBytes(payload.Length.ToString(CultureInfo.InvariantCulture) + " ");
                    stream.Write(prefix, 0, prefix.Length);
                    stream.Write(payload, 0, payload.Length);
                    _backoff = TimeSpan.Zero;                                          // delivered: the next failure backs off from the start
                    return;
                }
                // Not after a send timeout: the retry hid it (FailedSends stayed 0) and doubled the stall.
                catch (Exception ex) when (hadConnection && attempt == 0 && !IsTimeout(ex))
                {
                    ResetTcp();                                                       // stale connection: reconnect once
                }
            }
        }

        private void Connect()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (now < _retryAtTimestamp)
                throw new SocketException((int)SocketError.TryAgain); // backing off after a failed connect: don't block
            if (_closing) throw new ObjectDisposedException(nameof(SyslogSink));   // a stale-connection retry after Dispose began
            // Dual-stack: a TcpClient with no address family is IPv4-only on .NET Framework, so "::1" never connected.
            var client = Socket.OSSupportsIPv6 ? new TcpClient(AddressFamily.InterNetworkV6) : new TcpClient();
            if (Socket.OSSupportsIPv6) client.Client.DualMode = true;
            client.NoDelay = true;
            client.SendTimeout = 5000;
            _inUse = client;
            if (_closing) { client.Dispose(); throw new ObjectDisposedException(nameof(SyslogSink)); }   // Dispose missed it
            try
            {
                // TcpClient.Connect has no timeout (an unreachable host takes ~21 s on Windows), so race the async connect.
                System.Threading.Tasks.Task connect = client.ConnectAsync(_host, _port);
                // Rounded up to a whole millisecond: Wait truncates, so under 1 ms the connect was never waited for and
                // every connect to a live collector failed into the back-off.
                if (!connect.Wait(TimeSpan.FromTicks((_connectTimeout.Ticks + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond)))
                {
                    _ = connect.ContinueWith(t => _ = t.Exception, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
                    throw new SocketException((int)SocketError.TimedOut);
                }
                _tcp = client;
                _tcpStream = client.GetStream();
                _retryAtTimestamp = 0;
            }
            catch (Exception ex)
            {
                client.Dispose();
                BackOff();
                if (ex is AggregateException agg && agg.InnerException != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(agg.InnerException).Throw();
                throw;
            }
        }

        private void BackOff()
        {
            _backoff = _backoff == TimeSpan.Zero ? MinBackoff : TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, MaxBackoff.Ticks));
            _retryAtTimestamp = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(_backoff.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        }

        private static bool IsTimeout(Exception ex)
            => ex is System.IO.IOException && ex.InnerException is SocketException se
               && (se.SocketErrorCode == SocketError.TimedOut || se.SocketErrorCode == SocketError.WouldBlock);

        private void ResetTcp()
        {
            try { _tcpStream?.Dispose(); } catch { }
            try { _tcp?.Dispose(); } catch { }
            _tcpStream = null;
            _tcp = null;
        }

        // An exception whose ToString throws (a broken override) took the log call down. ToString recurses once per
        // level of inner exceptions and copies the inner text at each: a chain 20,000 deep overflowed the stack (which
        // no catch stops) and one 10,000 deep took 12 s, and a cycle made by reflection overflowed too. Up to 64 levels
        // (and 10,000 copies of a message, below) keep the runtime's own text; past that, each of the first 256 exceptions gets its type,
        // message and stack, walked without recursion.
        private static string Describe(Exception ex)
        {
            var walk = new System.Collections.Generic.Stack<(Exception Exception, int Depth, int Aggregates)>();
            walk.Push((ex, 0, 0));
            bool deep = false;
            long copies = 0;
            while (walk.Count > 0 && !deep)
            {
                var (e, depth, aggregates) = walk.Pop();
                // The runtime's text repeats a message once for each aggregate above it (in each one's Message): 64 nested
                // aggregates of 150 messages each made 33.6M characters, over a second a call, though 10,000 exceptions
                // were allowed. So each counts once more per aggregate above it; a flat aggregate stays cheap.
                copies += aggregates + 1;
                if (depth > 64 || copies > 10_000) deep = true;
                else if (e is AggregateException agg) foreach (Exception inner in agg.InnerExceptions) walk.Push((inner, depth + 1, aggregates + 1));
                else if (e.InnerException != null) walk.Push((e.InnerException, depth + 1, aggregates));
            }
            if (!deep)
            {
                try { return ex.ToString(); }
                catch (Exception inner) { return ex.GetType().FullName + " (its ToString threw " + inner.GetType().FullName + ")"; }
            }
            var seen = new System.Collections.Generic.List<Exception>();
            var todo = new System.Collections.Generic.Stack<Exception>();
            todo.Push(ex);
            bool again = false, more = false;
            while (todo.Count > 0)
            {
                Exception e = todo.Pop();
                if (seen.Exists(s => ReferenceEquals(s, e))) { again = true; continue; }
                if (seen.Count == 256) { more = true; break; }
                seen.Add(e);
                if (e is AggregateException agg)
                {
                    var inner = agg.InnerExceptions;
                    for (int i = inner.Count - 1; i >= 0; i--) todo.Push(inner[i]);
                }
                else if (e.InnerException != null) todo.Push(e.InnerException);
            }
            var sb = new StringBuilder();
            for (int i = 0; i < seen.Count; i++)
            {
                Exception e = seen[i];
                if (i > 0) sb.Append(System.Environment.NewLine).Append(" ---> ");
                sb.Append(e.GetType().FullName).Append(": ");
                try { sb.Append(ReadMessage(e)); }
                catch (Exception inner) { sb.Append("(its Message threw ").Append(inner.GetType().FullName).Append(')'); }
                string? trace;
                try { trace = e.StackTrace; }
                catch (Exception) { trace = null; }
                if (!string.IsNullOrEmpty(trace)) sb.Append(System.Environment.NewLine).Append(trace);
            }
            if (again) sb.Append(System.Environment.NewLine).Append(" ---> (an exception shown above appears again)");
            if (more) sb.Append(System.Environment.NewLine).Append(" ---> (more inner exceptions not shown)");
            return sb.ToString();
        }

        // AggregateException.Message (on .NET Core) holds the message of every exception inside it, read recursively: a
        // chain of aggregates thousands deep overflowed the stack (which no catch stops), one made by reflection to contain
        // itself never returned, and a wide or deep one was huge. Past 32 levels or 256 exceptions inside, only the
        // aggregate's own message is read.
        private static string ReadMessage(Exception ex)
        {
            if (ex is AggregateException agg && !Shallow(agg))
                return (OwnMessage(agg) ?? agg.GetType().FullName) + " (the messages inside are nested too deeply to show)";
            return ex.Message;
        }

        private static bool Shallow(AggregateException agg)
        {
            var todo = new System.Collections.Generic.Stack<(AggregateException Aggregate, int Depth)>();
            todo.Push((agg, 0));
            int count = 0;   // the exceptions inside, not the aggregate itself (it started at 1, so exactly 256 cut)
            while (todo.Count > 0)
            {
                var (a, depth) = todo.Pop();
                var inner = a.InnerExceptions;
                if (inner.Count == 0) continue;
                count += inner.Count;
                if (depth == 32 || count > 256) return false;
                foreach (Exception e in inner)
                    if (e is AggregateException nested) todo.Push((nested, depth + 1));
            }
            return true;
        }

        // The message the aggregate was made with, without its members' (Exception's own field, on every runtime).
        private static string? OwnMessage(Exception ex)
        {
            try
            {
                return typeof(Exception).GetField("_message", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(ex) as string;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The RFC 5424 line for an event (no framing).</summary>
        public static string Format(LogEvent logEvent, SyslogFacility facility, string hostName, string appName, string procId)
        {
            if (logEvent is null) throw new ArgumentNullException(nameof(logEvent));
            int pri = (int)CheckFacility(facility, nameof(facility)) * 8 + Severity(logEvent.Level);
            string timestamp = logEvent.Timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture);
            string msgId = Token(logEvent.Category, 32);
            string message = logEvent.Exception == null ? logEvent.Message : logEvent.Message + " | " + Describe(logEvent.Exception);
            // RFC 5424 6.4: a MSG in UTF-8 starts with a BOM; without it a collector may take the bytes as another charset.
            foreach (char c in message)
                if (c > 127) { message = "\uFEFF" + message; break; }
            return "<" + pri.ToString(CultureInfo.InvariantCulture) + ">1 " + timestamp + " " + Token(hostName, 255) + " " + Token(appName, 48)
                   + " " + Token(procId, 128) + " " + msgId + " - " + message;
        }

        /// <summary>Syslog severity: Fatal→2 (critical), Error→3, Warning→4, Info→6, Debug/Trace→7.</summary>
        public static int Severity(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Fatal: return 2;
                case LogLevel.Error: return 3;
                case LogLevel.Warning: return 4;
                case LogLevel.Info: return 6;
                default: return 7;
            }
        }

        // RFC 5424 facilities are 0-23; a larger value made a PRI another facility's (or past 191, an invalid header).
        private static SyslogFacility CheckFacility(SyslogFacility facility, string name)
        {
            if ((int)facility < 0 || (int)facility > 23)
                throw new ArgumentOutOfRangeException(name, facility, "Facility must be 0-23.");
            return facility;
        }

        // RFC 5424 header fields: printable US-ASCII without spaces, length-limited; empty → "-" (NILVALUE).
        private static string Token(string? value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) return "-";
            var sb = new StringBuilder(Math.Min(value!.Length, maxLength));
            for (int i = 0; i < value.Length; i++)
            {
                if (sb.Length == maxLength) break;
                char c = value[i];
                sb.Append(c > 32 && c < 127 ? c : '_');
                // One character, one placeholder: a surrogate pair (an emoji in an app name) became "__".
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) i++;
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            _closing = true;
            try { _inUse?.Dispose(); } catch { }   // fails a blocked connect or send now, so the gate frees
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _udp?.Dispose();
                ResetTcp();
            }
        }
    }
}
