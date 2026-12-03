using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PhoneStage
{
    internal sealed class UsbAndroidDevice
    {
        public string Serial;
        public string Model;
        public string State;

        public override string ToString()
        {
            string name = string.IsNullOrEmpty(Model) ? "USB 安卓" : Model;
            string status = State == "device" ? "已授权" : State == "unauthorized" ? "等待手机授权" : "等待连接";
            return name + "  ·  " + Serial + "  ·  " + status;
        }
    }

    internal sealed class AndroidPairing
    {
        private sealed class Service
        {
            public string Name, Type;
            public IPEndPoint Address;
        }

        private sealed class Reply
        {
            public int ExitCode;
            public string Output;
        }

        private readonly string scrcpy;
        private readonly string adb;
        private const string PairingType = "_adb-tls-pairing._tcp";
        private const string ConnectType = "_adb-tls-connect._tcp";

        public AndroidPairing(string scrcpyPath) : this(scrcpyPath, FindAdb(scrcpyPath)) { }

        internal AndroidPairing(string scrcpyPath, string adbPath)
        {
            scrcpy = scrcpyPath;
            adb = adbPath;
            if (adb == null) throw new InvalidOperationException("找不到 ADB，请重新安装手机同屏或选择已有的 scrcpy。");
        }

        public static string FindScrcpy(string rememberedPath)
        {
            if (File.Exists(rememberedPath)) return rememberedPath;
            string root = AppDomain.CurrentDomain.BaseDirectory;
            string beside = Path.Combine(root, "scrcpy.exe");
            if (File.Exists(beside)) return beside;
            try {
                foreach (string dir in Directory.GetDirectories(root, "scrcpy*")) {
                    string executable = Path.Combine(dir, "scrcpy.exe");
                    if (File.Exists(executable)) return executable;
                }
            } catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator)) {
                string candidate;
                try { candidate = Path.Combine(dir.Trim('"'), "scrcpy.exe"); }
                catch (ArgumentException) { continue; }
                if (Path.IsPathRooted(candidate) && File.Exists(candidate)) return candidate;
            }
            return null;
        }

        internal static string FindAdb(string scrcpyPath = null)
        {
            // Reuse the running adb installation so pairing a phone won't restart another project's server.
            foreach (Process process in Process.GetProcessesByName("adb")) {
                using (process) {
                    try {
                        string running = process.MainModule.FileName;
                        if (File.Exists(running)) return running;
                    } catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }

            string[] candidates = {
                Environment.GetEnvironmentVariable("ADB"),
                string.IsNullOrEmpty(scrcpyPath) ? null : Path.Combine(Path.GetDirectoryName(scrcpyPath), "adb.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "adb", "adb.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe"),
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public string Pair(string pin, string manualAddress)
        {
            if (!Regex.IsMatch(pin, "^[0-9]{6}$")) throw new InvalidOperationException("请输入手机弹窗里的 6 位配对码。");
            IPEndPoint endpoint = manualAddress.Length == 0 ? FindPairingEndpoint() : ParseAddress(manualAddress, "配对弹窗");
            Reply reply = Run("pair " + endpoint, pin);
            if (reply.ExitCode != 0 || reply.Output.IndexOf("Successfully paired", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("配对失败。请重新打开手机的配对码弹窗，核对当前配对码再试。");

            string guid = Regex.Match(reply.Output, @"guid=([^\]\s]+)").Groups[1].Value;
            string device = FindOnline(endpoint.Address, guid);
            if (device != null) return device;

            var connectAddresses = ReadServices()
                .Where(service => service.Type == ConnectType && service.Address.Address.Equals(endpoint.Address)
                    && (guid.Length == 0 || service.Name.Equals(guid, StringComparison.OrdinalIgnoreCase)))
                .Select(service => service.Address).Distinct().ToArray();
            if (connectAddresses.Length == 1) Run("connect " + connectAddresses[0], null);

            for (int attempt = 0; attempt < 6; attempt++) {
                Thread.Sleep(350);
                device = FindOnline(endpoint.Address, guid);
                if (device != null) return device;
            }
            throw new InvalidOperationException("配对成功，连接尚未出现。请填手机「无线调试」主页的 IP 和端口，再点「已配对，直接连」。");
        }

        public string ConnectPaired(string manualAddress)
        {
            if (manualAddress.Length > 0) {
                IPEndPoint address = ParseAddress(manualAddress, "无线调试主页");
                Run("connect " + address, null);
                string connected = FindOnline(address.Address, "");
                if (connected != null) return connected;
                throw new InvalidOperationException("连接未成功。请确认无线调试开启，并使用主页显示的连接端口。");
            }

            var online = ReadOnline();
            if (online.Length == 1) return online[0];
            if (online.Length == 0) {
                var endpoints = ReadServices().Where(service => service.Type == ConnectType)
                    .Select(service => service.Address).Distinct().ToArray();
                if (endpoints.Length == 1) return ConnectPaired(endpoints[0].ToString());
            }
            throw new InvalidOperationException("请填目标手机「无线调试」主页显示的 IP 和端口，再点「已配对，直接连」。");
        }

        public UsbAndroidDevice[] FindUsbDevices()
        {
            var devices = new List<UsbAndroidDevice>();
            Reply reply = Run("devices -l", null);
            if (reply.ExitCode != 0) throw new InvalidOperationException("安卓连接工具暂时无法读取设备，请重试。");

            foreach (Match row in Regex.Matches(reply.Output, @"(?m)^(?<serial>\S+)[ \t]+(?<state>device|unauthorized|offline)\b(?<details>[^\r\n]*)")) {
                string serial = row.Groups["serial"].Value;
                string details = row.Groups["details"].Value;
                bool hasUsbPath = Regex.IsMatch(details, @"\busb:\S+");
                // The Windows ADB USB backend can omit the usb: field from devices -l.
                if (!hasUsbPath && (serial.Contains(":") || serial.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase)
                    || serial.IndexOf("._adb-", StringComparison.OrdinalIgnoreCase) >= 0)) continue;

                string model = Regex.Match(details, @"\bmodel:(\S+)").Groups[1].Value.Replace('_', ' ');
                devices.Add(new UsbAndroidDevice { Serial = serial, State = row.Groups["state"].Value, Model = model });
            }
            return devices.ToArray();
        }

        public IPAddress ReadWifiAddress(string serial)
        {
            if (!Regex.IsMatch(serial, @"^[A-Za-z0-9_.:\[\]%-]+$")
                || !FindUsbDevices().Any(device => device.Serial == serial && device.State == "device"))
                throw new InvalidOperationException("请接好 USB 手机，并在手机上允许 USB 调试。");

            Reply addresses = Run("-s " + serial + " shell ip -o -4 addr show scope global", null);
            Match wifi = Regex.Match(addresses.Output, @"(?mi)^\d+:\s+(?:wlan|wifi)\d+\s+inet\s+(\d+(?:\.\d+){3})/");
            IPAddress address;
            if (wifi.Success && IPAddress.TryParse(wifi.Groups[1].Value, out address)) return address;
            throw new InvalidOperationException("没有读到手机的 Wi-Fi 地址。请先连上同一局域网，或填入手机上显示的观看地址。");
        }

        public void InstallScreenStream(string serial, string apkPath)
        {
            if (!FindUsbDevices().Any(device => device.Serial == serial && device.State == "device")
                || !Regex.IsMatch(serial, @"^[A-Za-z0-9_.:\[\]%-]+$"))
                throw new InvalidOperationException("请接好要安装的 USB 安卓手机，并在手机上确认 USB 调试。");

            using (var file = File.OpenRead(apkPath))
            using (var sha = SHA256.Create()) {
                string digest = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                if (digest != "430ED12567B2C331401FC83712B9855043E089AE733A24A33936F925472A0A2F")
                    throw new InvalidOperationException("ScreenStream 安装包与已验签的 4.5.2 版本不一致。");
            }

            string packageCommand = "-s " + serial + " shell dumpsys package info.dvkr.screenstream";
            Match installed = Regex.Match(Run(packageCommand, null).Output, @"(?m)^\s*versionCode=([0-9]+)");
            int version;
            if (!installed.Success || !int.TryParse(installed.Groups[1].Value, out version) || version < 45002) {
                // A relative ASCII filename also works when the Windows folder has Chinese characters.
                Reply install = Run("-s " + serial + " install --no-streaming -r ScreenStream-4.5.2.apk", null,
                    90000, Path.GetDirectoryName(apkPath));
                if (install.ExitCode != 0 || !Regex.IsMatch(install.Output, @"(?m)^Success\s*$")) {
                    if (install.Output.Contains("INSTALL_FAILED_ABORTED") || install.Output.Contains("INSTALL_FAILED_USER_RESTRICTED"))
                        throw new InvalidOperationException("手机尚未确认安装。请解锁手机，重新点击安装，并查看手机上的确认提示。");
                    if (install.Output.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE"))
                        throw new InvalidOperationException("手机已有不同签名的 ScreenStream。请继续使用现有版本，或用原渠道更新。");
                    Match failure = Regex.Match(install.Output, @"INSTALL_FAILED_[A-Z_]+");
                    throw new InvalidOperationException("安装未完成" + (failure.Success ? "（" + failure.Value + "）" : "。请检查 USB 连接后再试。"));
                }
            }
            Match verified = Regex.Match(Run(packageCommand, null).Output, @"(?m)^\s*versionCode=([0-9]+)");
            if (!verified.Success || !int.TryParse(verified.Groups[1].Value, out version) || version < 45002)
                throw new InvalidOperationException("手机未返回可核对的 ScreenStream 版本。");
        }

        public Process OpenWindow(string serial, string title)
        {
            if (!Regex.IsMatch(serial, @"^[A-Za-z0-9_.:\[\]%-]+$") || !Regex.IsMatch(title, @"^Android-[0-9]+$"))
                throw new InvalidOperationException("安卓设备标识无效，请重新连接。");

            var settings = new ProcessStartInfo(scrcpy, "--serial=" + serial + " --window-title=" + title + " --no-audio --max-fps=30") {
                WorkingDirectory = Path.GetDirectoryName(scrcpy), UseShellExecute = false, CreateNoWindow = true,
            };
            settings.EnvironmentVariables["ADB"] = adb;
            Process process = Process.Start(settings);
            if (process == null) throw new InvalidOperationException("无法启动安卓投屏窗口。");
            if (process.WaitForExit(400)) {
                process.Dispose();
                throw new InvalidOperationException("投屏程序启动后退出。请保持手机解锁，确认无线调试已连接后再试。");
            }
            return process;
        }

        private IPEndPoint FindPairingEndpoint()
        {
            var endpoints = ReadServices().Where(service => service.Type == PairingType)
                .Select(service => service.Address).Distinct().ToArray();
            if (endpoints.Length == 1) return endpoints[0];
            if (endpoints.Length == 0) throw new InvalidOperationException("请保持手机配对码弹窗打开。自动发现仍失败时，填入弹窗里的 IP 和端口。");
            throw new InvalidOperationException("检测到多台手机等待配对。请填目标手机配对码弹窗里的 IP 和端口。");
        }

        private Service[] ReadServices()
        {
            var devices = new List<Service>();
            Reply reply = Run("mdns services", null);
            foreach (Match match in Regex.Matches(reply.Output, @"(?m)^\s*(\S+)[ \t]+(_adb-tls-(?:pairing|connect)\._tcp\.?)[ \t]+(\S+)[ \t]*\r?$")) {
                IPEndPoint address;
                if (!TryAddress(match.Groups[3].Value, out address)) continue;
                devices.Add(new Service { Name = match.Groups[1].Value, Type = match.Groups[2].Value.TrimEnd('.'), Address = address });
            }
            return devices.ToArray();
        }

        private string[] ReadOnline()
        {
            Reply reply = Run("devices -l", null);
            return Regex.Matches(reply.Output, @"(?m)^([A-Za-z0-9_.:\[\]%-]+)[ \t]+device\b").Cast<Match>()
                .Select(match => match.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private string FindOnline(IPAddress ip, string guid)
        {
            string[] devices = ReadOnline();
            if (guid.Length > 0) {
                string named = devices.FirstOrDefault(device => device.TrimEnd('.').Equals(guid + "." + ConnectType, StringComparison.OrdinalIgnoreCase));
                if (named != null) return named;
            }
            return devices.FirstOrDefault(device => {
                IPEndPoint address;
                return TryAddress(device, out address) && address.Address.Equals(ip);
            });
        }

        private static IPEndPoint ParseAddress(string value, string location)
        {
            IPEndPoint address;
            if (TryAddress(value, out address)) return address;
            throw new InvalidOperationException("请填写手机「" + location + "」里显示的 IP:端口。");
        }

        private static bool TryAddress(string value, out IPEndPoint endpoint)
        {
            endpoint = null;
            int boundary = value.LastIndexOf(':');
            if (boundary <= 0) return false;
            IPAddress ip;
            int port;
            if (!IPAddress.TryParse(value.Substring(0, boundary).Trim('[', ']'), out ip)
                || !int.TryParse(value.Substring(boundary + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port)
                || port <= 0 || port > 65535) return false;
            endpoint = new IPEndPoint(ip, port);
            return true;
        }

        private Reply Run(string args, string pin, int timeout = 12000, string workingDirectory = "")
        {
            var start = new ProcessStartInfo(adb, args) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDirectory,
                RedirectStandardInput = pin != null, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (Process process = Process.Start(start)) {
                if (process == null) throw new InvalidOperationException("无法启动安卓连接工具。");
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (pin != null) {
                    process.StandardInput.WriteLine(pin);
                    process.StandardInput.Close();
                }
                if (!process.WaitForExit(timeout)) {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    if (timeout > 12000) throw new TimeoutException("安装等待超时。请检查手机上的安装确认，再试一次。");
                    throw new TimeoutException("等待手机响应超时。请检查手机是否保持解锁，并在同一个 Wi-Fi 上。");
                }
                try {
                    if (!Task.WaitAll(new Task[] { stdout, stderr }, 1800))
                        throw new TimeoutException("安卓连接工具返回超时，请重试。");
                } catch (AggregateException) {
                    throw new IOException("Could not read the Android connection tool output.");
                }
                return new Reply { ExitCode = process.ExitCode, Output = stdout.Result + "\n" + stderr.Result };
            }
        }
    }
}
