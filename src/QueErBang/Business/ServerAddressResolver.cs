using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace QueErBang.Business
{
    /// <summary>
    /// Resolves "host + port" into the final TS3 voice endpoint.
    /// TeamSpeak domains commonly publish a DNS SRV record (_ts3._udp.example.com) that points to the
    /// real voice host and port (for example voice.example.com → node1.example.net:9987). TSLib's built-in resolver
    /// queries hard-coded public DNS servers that are unreachable on some networks, so we resolve SRV
    /// over HTTPS (DoH) first and hand a plain "host:port" to TSLib.
    /// </summary>
    public static class ServerAddressResolver
    {
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly ConcurrentDictionary<string, SrvCacheEntry> Cache = new ConcurrentDictionary<string, SrvCacheEntry>();
        private const int DefaultPort = 9987;

        private sealed class SrvCacheEntry
        {
            public string Target;
            public int Port;
            public DateTime ExpireUtc;
        }

        private static HttpClient CreateHttpClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
                // Older TLS stacks may not know Tls12; ignore.
            }
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-json"));
            client.DefaultRequestHeaders.UserAgent.ParseAdd("QueErBang/1.0");
            return client;
        }

        /// <summary>Removes scheme, path and whitespace from user input, returning a bare host name.</summary>
        public static string CleanHost(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var s = raw.Trim();
            var scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            var cut = s.IndexOfAny(new[] { '/', '?', '#' });
            if (cut >= 0) s = s.Substring(0, cut);
            var at = s.LastIndexOf('@');
            if (at >= 0) s = s.Substring(at + 1);
            return s.Trim();
        }

        /// <summary>
        /// Splits "host:port" input. IPv6 literals in brackets are supported. Returns true when a valid
        /// port was present in the input.
        /// </summary>
        public static bool TrySplitHostPort(string input, out string host, out int port)
        {
            host = string.Empty;
            port = DefaultPort;
            var s = CleanHost(input);
            if (s.Length == 0) return false;

            if (s.StartsWith("["))
            {
                var close = s.IndexOf(']');
                if (close > 1)
                {
                    host = s.Substring(1, close - 1);
                    if (close + 1 < s.Length && s[close + 1] == ':' && int.TryParse(s.Substring(close + 2), out var p6) && IsValidPort(p6))
                    {
                        port = p6;
                        return true;
                    }
                    return false;
                }
            }

            var firstColon = s.IndexOf(':');
            if (firstColon > 0 && s.IndexOf(':', firstColon + 1) < 0)
            {
                var left = s.Substring(0, firstColon);
                var right = s.Substring(firstColon + 1);
                if (int.TryParse(right, out var p) && IsValidPort(p))
                {
                    host = left;
                    port = p;
                    return true;
                }
            }

            host = s;
            return false;
        }

        public static bool IsValidPort(int port) => port > 0 && port <= 65535;

        /// <summary>Resolves SRV over DoH when possible; otherwise returns the original host:port.</summary>
        public static async Task<string> ResolveAsync(string rawHost, int port, Action<string> log)
        {
            var host = CleanHost(rawHost);
            if (host.Length == 0) throw new ArgumentException("服务器地址不能为空");

            // If the user pasted "host:port" into the host box, honour the embedded port.
            if (TrySplitHostPort(host, out var splitHost, out var splitPort))
            {
                host = splitHost;
                port = splitPort;
            }
            if (!IsValidPort(port)) port = DefaultPort;

            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                return "127.0.0.1:" + port;

            if (IPAddress.TryParse(host, out var ip))
                return Format(ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "[" + ip + "]" : ip.ToString(), port);

            // A custom port is an explicit user choice; do not override it with a DNS SRV record.
            if (port != DefaultPort)
            {
                log?.Invoke("使用指定端口：" + host + ":" + port);
                return Format(host, port);
            }

            if (Cache.TryGetValue(host, out var cached) && cached.ExpireUtc > DateTime.UtcNow)
            {
                log?.Invoke("使用缓存的 SRV 解析：" + host + " → " + cached.Target + ":" + cached.Port);
                return Format(cached.Target, cached.Port);
            }

            log?.Invoke("正在解析服务器地址 " + host + " …");
            var srv = await QuerySrvAsync(host).ConfigureAwait(false);
            if (srv != null)
            {
                Cache[host] = new SrvCacheEntry { Target = srv.Item1, Port = srv.Item2, ExpireUtc = DateTime.UtcNow.AddMinutes(5) };
                log?.Invoke("SRV 解析成功：" + host + " → " + srv.Item1 + ":" + srv.Item2);
                return Format(srv.Item1, srv.Item2);
            }

            log?.Invoke("未发现 SRV 记录，按 " + host + ":" + port + " 连接");
            return Format(host, port);
        }

        private static string Format(string host, int port) => host + ":" + port;

        private static async Task<Tuple<string, int>> QuerySrvAsync(string host)
        {
            // 1) Native Windows DNS (dnsapi.dll). Uses the system resolver, so no internet HTTP access is required
            //    and it stays correct behind VPNs / corporate DNS. Run on a worker thread: DnsQuery_W is
            //    synchronous and can block for seconds when DNS is slow or a VPN is reconnecting.
            var native = await Task.Run(() => QuerySrvNative(host)).ConfigureAwait(false);
            if (native != null) return native;

            // 2) DoH fallback for machines where the Windows DNS client cannot see SRV records.
            var name = "_ts3._udp." + host;
            var endpoints = new[]
            {
                "https://dns.google/resolve?name=" + Uri.EscapeDataString(name) + "&type=SRV",
                "https://cloudflare-dns.com/dns-query?name=" + Uri.EscapeDataString(name) + "&type=SRV"
            };

            foreach (var endpoint in endpoints)
            {
                try
                {
                    var json = await Http.GetStringAsync(endpoint).ConfigureAwait(false);
                    var root = JObject.Parse(json);
                    var answers = root["Answer"] as JArray;
                    if (answers == null) continue;

                    Tuple<string, int> best = null;
                    int bestPriority = int.MaxValue;
                    int bestWeight = -1;
                    foreach (var answer in answers.OfType<JObject>())
                    {
                        if ((int?)answer["type"] != 33) continue; // SRV
                        var data = (string)answer["data"];
                        if (string.IsNullOrWhiteSpace(data)) continue;
                        var parts = data.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 4) continue;
                        if (!int.TryParse(parts[0], out var priority) || !int.TryParse(parts[1], out var weight) || !int.TryParse(parts[2], out var srvPort))
                            continue;
                        var target = parts[3].TrimEnd('.');
                        if (target.Length == 0 || !IsValidPort(srvPort)) continue;
                        if (priority < bestPriority || (priority == bestPriority && weight > bestWeight))
                        {
                            bestPriority = priority;
                            bestWeight = weight;
                            best = Tuple.Create(target, srvPort);
                        }
                    }

                    if (best != null) return best;
                }
                catch
                {
                    // Try the next DoH provider; failures are non-fatal and fall back to the literal host.
                }
            }
            return null;
        }

        // ------------------------------------------------------------------ native DNS SRV lookup

        [DllImport("dnsapi.dll", EntryPoint = "DnsQuery_W", CharSet = CharSet.Unicode)]
        private static extern int DnsQuery(string name, ushort type, uint options, IntPtr extra, out IntPtr results, IntPtr reserved);

        [DllImport("dnsapi.dll", EntryPoint = "DnsRecordListFree")]
        private static extern void DnsRecordListFree(IntPtr list, int freeType);

        private const ushort DnsTypeSrv = 33;

        /// <summary>
        /// Queries "_ts3._udp.&lt;host&gt;" through the Windows DNS client (DnsQuery_W) and walks the
        /// DNS_RECORD linked list manually. Offsets are derived from IntPtr.Size so the code works on
        /// both x64 and x86. Returns null when no usable SRV record exists.
        /// </summary>
        private static Tuple<string, int> QuerySrvNative(string host)
        {
            IntPtr list;
            int rc;
            try
            {
                rc = DnsQuery("_ts3._udp." + host, DnsTypeSrv, 0, IntPtr.Zero, out list, IntPtr.Zero);
            }
            catch
            {
                return null;
            }
            if (rc != 0 || list == IntPtr.Zero) return null;

            try
            {
                int ps = IntPtr.Size;
                int dataOffset = ps * 2 + 16; // pNext, pszName, wType(2), wDataLength(2), Flags(4), dwTtl(4), dwReserved(4)
                Tuple<string, int> best = null;
                int bestPriority = int.MaxValue;
                int bestWeight = -1;

                IntPtr record = list;
                int guard = 0;
                while (record != IntPtr.Zero && guard++ < 64)
                {
                    ushort type = (ushort)Marshal.ReadInt16(record, ps * 2);
                    if (type == DnsTypeSrv)
                    {
                        IntPtr data = IntPtr.Add(record, dataOffset);
                        IntPtr targetPtr = Marshal.ReadIntPtr(data, 0);
                        int priority = (ushort)Marshal.ReadInt16(data, ps);
                        int weight = (ushort)Marshal.ReadInt16(data, ps + 2);
                        int port = (ushort)Marshal.ReadInt16(data, ps + 4);
                        string target = targetPtr == IntPtr.Zero ? null : Marshal.PtrToStringUni(targetPtr);
                        if (!string.IsNullOrWhiteSpace(target) && IsValidPort(port))
                        {
                            if (priority < bestPriority || (priority == bestPriority && weight > bestWeight))
                            {
                                bestPriority = priority;
                                bestWeight = weight;
                                best = Tuple.Create(target.TrimEnd('.'), port);
                            }
                        }
                    }
                    record = Marshal.ReadIntPtr(record, 0);
                }
                return best;
            }
            catch
            {
                return null;
            }
            finally
            {
                try { DnsRecordListFree(list, 0); } catch { }
            }
        }
    }
}