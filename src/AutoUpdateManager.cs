using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace HisHotkey
{
    public class UpdateManifest
    {
        public string version { get; set; }
        public string downloadUrl { get; set; }
        public string sha256 { get; set; }
        public string releaseNotes { get; set; }
        public string publishedAt { get; set; }
    }

    public class PendingUpdateMetadata
    {
        public string version { get; set; }
        public string sha256 { get; set; }
        public string releaseNotes { get; set; }
        public string stagedAtUtc { get; set; }
    }

    public class UpdateCheckResult
    {
        public bool Success { get; set; }
        public bool UpdateAvailable { get; set; }
        public bool StagedReady { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseNotes { get; set; }
        public string Message { get; set; }
    }

    public class AutoUpdateManager : IDisposable
    {
        private const int InitialCheckDelayMs = 12000;
        private const int PeriodicCheckIntervalMs = 4 * 60 * 60 * 1000;
        private const int BackgroundManifestTimeoutMs = 8000;
        private const int ManualManifestTimeoutMs = 15000;
        private const int DownloadTimeoutMs = 60000;
        private const long MinExeSizeBytes = 4096;
        private const long MaxExeSizeBytes = 50L * 1024L * 1024L;

        public static volatile bool RestartRequestedForUpdate = false;
        public static string[] RestartArgs = null;

        private readonly AppConfig _config;
        private readonly object _stateLock = new object();
        private System.Threading.Timer _timer;
        private int _checking = 0;
        private bool _disposed = false;
        private PendingUpdateMetadata _stagedUpdate;

        public event Action<string> LogMessage;
        public event Action<PendingUpdateMetadata> UpdateStaged;
        public event Action<UpdateCheckResult> CheckCompleted;

        public PendingUpdateMetadata StagedUpdate
        {
            get
            {
                lock (_stateLock)
                {
                    return _stagedUpdate;
                }
            }
        }

        public static Version CurrentVersion
        {
            get
            {
                try
                {
                    Version v = Assembly.GetExecutingAssembly().GetName().Version;
                    if (v != null)
                        return NormalizeVersion(v);
                }
                catch
                {
                }
                return new Version(1, 0, 0, 0);
            }
        }

        public static string CurrentVersionString
        {
            get
            {
                Version v = CurrentVersion;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        public static string UpdatesDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "updates"); }
        }

        public static string StagedExePath
        {
            get { return Path.Combine(UpdatesDir, "HisHotkey.new.exe"); }
        }

        public static string PendingMetaPath
        {
            get { return Path.Combine(UpdatesDir, "pending.json"); }
        }

        public static string CurrentExePath
        {
            get
            {
                try
                {
                    string file = Process.GetCurrentProcess().MainModule.FileName;
                    if (!string.IsNullOrEmpty(file))
                        return file;
                }
                catch
                {
                }
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HisHotkey.exe");
            }
        }

        public AutoUpdateManager(AppConfig config)
        {
            _config = config;
            PendingUpdateMetadata existing;
            if (HasValidStagedUpdate(out existing))
            {
                _stagedUpdate = existing;
            }
        }

        private void Log(string msg)
        {
            Action<string> h = LogMessage;
            if (h != null) h(msg);
        }

        private void NotifyCheckCompleted(UpdateCheckResult res)
        {
            Action<UpdateCheckResult> h = CheckCompleted;
            if (h != null) h(res);
        }

        private void NotifyUpdateStaged(PendingUpdateMetadata meta)
        {
            Action<PendingUpdateMetadata> h = UpdateStaged;
            if (h != null) h(meta);
        }

        private static Version NormalizeVersion(Version v)
        {
            int maj = v.Major >= 0 ? v.Major : 0;
            int min = v.Minor >= 0 ? v.Minor : 0;
            int bld = v.Build >= 0 ? v.Build : 0;
            int rev = v.Revision >= 0 ? v.Revision : 0;
            return new Version(maj, min, bld, rev);
        }

        public static bool TryParseVersion(string raw, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(1).Trim();

            int dashIdx = s.IndexOf('-');
            if (dashIdx >= 0) s = s.Substring(0, dashIdx);
            int plusIdx = s.IndexOf('+');
            if (plusIdx >= 0) s = s.Substring(0, plusIdx);
            s = s.Trim();
            if (string.IsNullOrEmpty(s))
                return false;

            string[] parts = s.Split('.');
            if (parts.Length < 2 || parts.Length > 4)
                return false;

            int[] nums = new int[4];
            for (int i = 0; i < parts.Length; i++)
            {
                int val;
                if (!int.TryParse(parts[i], out val) || val < 0)
                    return false;
                nums[i] = val;
            }

            version = new Version(nums[0], nums[1], nums[2], nums[3]);
            return true;
        }

        public static bool IsNewerVersion(string candidateRaw, Version current)
        {
            Version candidate;
            if (!TryParseVersion(candidateRaw, out candidate))
                return false;
            Version curNorm = NormalizeVersion(current ?? new Version(0, 0, 0, 0));
            return candidate > curNorm;
        }

        private static string GetStringField(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return "";
            object val;
            if (dict.TryGetValue(key, out val) && val != null)
                return Convert.ToString(val);
            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                    return Convert.ToString(kv.Value);
            }
            return "";
        }

        private static object GetObjectField(Dictionary<string, object> dict, string key)
        {
            if (dict == null || string.IsNullOrEmpty(key)) return null;
            object val;
            if (dict.TryGetValue(key, out val))
                return val;
            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            }
            return null;
        }

        public static UpdateManifest ParseManifestJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                if (dict == null) return null;

                UpdateManifest m = new UpdateManifest();
                m.version = GetStringField(dict, "version").Trim();
                m.downloadUrl = GetStringField(dict, "downloadUrl").Trim();
                m.sha256 = GetStringField(dict, "sha256").Trim();
                m.releaseNotes = GetStringField(dict, "releaseNotes").Trim();
                m.publishedAt = GetStringField(dict, "publishedAt").Trim();

                if (string.IsNullOrEmpty(m.version) || string.IsNullOrEmpty(m.downloadUrl))
                    return null;
                return m;
            }
            catch
            {
                return null;
            }
        }

        public static UpdateManifest ParseGithubReleaseJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                if (dict == null) return null;

                string tag = GetStringField(dict, "tag_name").Trim();
                string body = GetStringField(dict, "body").Trim();
                string published = GetStringField(dict, "published_at").Trim();

                object assetsObj = GetObjectField(dict, "assets");
                ArrayList assets = assetsObj as ArrayList;
                if (assets == null) return null;

                string chosenUrl = "";
                string chosenSha = "";
                for (int i = 0; i < assets.Count; i++)
                {
                    Dictionary<string, object> asset = assets[i] as Dictionary<string, object>;
                    if (asset == null) continue;
                    string name = GetStringField(asset, "name").Trim();
                    string url = GetStringField(asset, "browser_download_url").Trim();
                    string digest = GetStringField(asset, "digest").Trim();

                    bool exactExe = string.Equals(name, "HisHotkey.exe", StringComparison.OrdinalIgnoreCase);
                    bool anyExe = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    if ((exactExe || (anyExe && string.IsNullOrEmpty(chosenUrl))) && !string.IsNullOrEmpty(url))
                    {
                        chosenUrl = url;
                        if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            chosenSha = digest.Substring("sha256:".Length).Trim();
                        else
                            chosenSha = digest;
                        if (exactExe) break;
                    }
                }

                if (string.IsNullOrEmpty(tag) || string.IsNullOrEmpty(chosenUrl))
                    return null;

                return new UpdateManifest
                {
                    version = tag,
                    downloadUrl = chosenUrl,
                    sha256 = chosenSha,
                    releaseNotes = body,
                    publishedAt = published
                };
            }
            catch
            {
                return null;
            }
        }

        public static string ComputeFileSha256(string filePath)
        {
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static bool IsValidWindowsPeFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return false;
            try
            {
                FileInfo fi = new FileInfo(filePath);
                if (fi.Length < MinExeSizeBytes || fi.Length > MaxExeSizeBytes)
                    return false;
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    return b0 == 0x4D && b1 == 0x5A; // 'MZ'
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool IsAllowedDownloadUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;
            return url.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsValidSha256Hex(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length != 64)
                return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex) return false;
            }
            return true;
        }

        public static bool VerifyStagedFile(string exePath, string expectedSha256)
        {
            if (!IsValidWindowsPeFile(exePath))
                return false;

            if (string.IsNullOrWhiteSpace(expectedSha256))
                return false;

            try
            {
                string expected = expectedSha256.Trim();
                if (expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    expected = expected.Substring("sha256:".Length).Trim();
                if (!IsValidSha256Hex(expected))
                    return false;
                string actual = ComputeFileSha256(exePath);
                return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool ApplyStagedFileSwap(string targetExePath, string stagedExePath, string expectedSha256, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(targetExePath) || string.IsNullOrEmpty(stagedExePath))
            {
                error = "Đường dẫn tệp cập nhật không hợp lệ.";
                return false;
            }
            if (!VerifyStagedFile(stagedExePath, expectedSha256))
            {
                error = "Tệp cập nhật không hợp lệ hoặc sai mã kiểm tra SHA-256.";
                return false;
            }

            string backupPath = targetExePath + ".old";
            try
            {
                if (File.Exists(backupPath))
                    File.Delete(backupPath);
            }
            catch
            {
                backupPath = targetExePath + ".old." + Environment.TickCount;
            }

            bool movedOld = false;
            try
            {
                if (File.Exists(targetExePath))
                {
                    File.Move(targetExePath, backupPath);
                    movedOld = true;
                }
                File.Move(stagedExePath, targetExePath);
                return true;
            }
            catch (Exception ex)
            {
                if (movedOld && File.Exists(backupPath) && !File.Exists(targetExePath))
                {
                    try { File.Move(backupPath, targetExePath); } catch { }
                }
                error = ex.Message;
                return false;
            }
        }

        public static bool HasValidStagedUpdate(out PendingUpdateMetadata meta)
        {
            meta = null;
            try
            {
                if (!File.Exists(PendingMetaPath) || !File.Exists(StagedExePath))
                    return false;

                string json = File.ReadAllText(PendingMetaPath, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                PendingUpdateMetadata parsed = ser.Deserialize<PendingUpdateMetadata>(json);
                if (parsed == null || string.IsNullOrWhiteSpace(parsed.version))
                {
                    CleanupStagedFiles();
                    return false;
                }

                if (!IsNewerVersion(parsed.version, CurrentVersion))
                {
                    CleanupStagedFiles();
                    return false;
                }

                if (!VerifyStagedFile(StagedExePath, parsed.sha256))
                {
                    CleanupStagedFiles();
                    return false;
                }

                meta = parsed;
                return true;
            }
            catch
            {
                CleanupStagedFiles();
                return false;
            }
        }

        private static void CleanupStagedFiles()
        {
            try { if (File.Exists(PendingMetaPath)) File.Delete(PendingMetaPath); } catch { }
            try { if (File.Exists(StagedExePath)) File.Delete(StagedExePath); } catch { }
        }

        public static bool TryApplyStagedUpdateAndRelaunch(string[] originalArgs)
        {
            PendingUpdateMetadata meta;
            if (!HasValidStagedUpdate(out meta))
                return false;

            string err;
            string currentExe = CurrentExePath;
            string oldVer = CurrentVersionString;
            if (!ApplyStagedFileSwap(currentExe, StagedExePath, meta.sha256, out err))
                return false;

            try { if (File.Exists(PendingMetaPath)) File.Delete(PendingMetaPath); } catch { }

            try
            {
                bool hasMin = false;
                if (originalArgs != null)
                {
                    for (int i = 0; i < originalArgs.Length; i++)
                    {
                        if (string.Equals(originalArgs[i], "--minimized", StringComparison.OrdinalIgnoreCase))
                            hasMin = true;
                    }
                }

                StringBuilder argSb = new StringBuilder();
                if (hasMin) argSb.Append("--minimized ");
                argSb.Append("--skip-update-apply --updated-from=");
                argSb.Append(oldVer);

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = currentExe;
                psi.Arguments = argSb.ToString();
                psi.WorkingDirectory = Path.GetDirectoryName(currentExe);
                psi.UseShellExecute = false;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void CleanupOldBackupExeAsync()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string exePath = CurrentExePath;
                    string dir = Path.GetDirectoryName(exePath);
                    string baseName = Path.GetFileName(exePath);
                    if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName))
                        return;

                    for (int attempt = 0; attempt < 10; attempt++)
                    {
                        bool anyLeft = false;
                        string[] olds;
                        try { olds = Directory.GetFiles(dir, baseName + ".old*"); }
                        catch { return; }

                        for (int i = 0; i < olds.Length; i++)
                        {
                            try
                            {
                                File.Delete(olds[i]);
                            }
                            catch
                            {
                                anyLeft = true;
                            }
                        }
                        if (!anyLeft) return;
                        Thread.Sleep(200);
                    }
                }
                catch
                {
                }
            });
        }

        public void StartPeriodicChecks()
        {
            if (_disposed || _timer != null) return;
            _timer = new System.Threading.Timer(delegate
            {
                if (_disposed || _config == null || !_config.AutoUpdateEnabled)
                    return;
                CheckNowAsync(false);
            }, null, InitialCheckDelayMs, PeriodicCheckIntervalMs);
        }

        public void Stop()
        {
            System.Threading.Timer t = _timer;
            _timer = null;
            if (t != null)
            {
                try { t.Dispose(); } catch { }
            }
        }

        public void CheckNowAsync(bool userInitiated)
        {
            if (_disposed) return;
            if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0)
            {
                if (userInitiated)
                {
                    NotifyCheckCompleted(new UpdateCheckResult
                    {
                        Success = true,
                        Message = "Đang kiểm tra cập nhật..."
                    });
                }
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    CheckAndStageWorker(userInitiated);
                }
                catch (Exception ex)
                {
                    if (userInitiated)
                    {
                        Log("Lỗi kiểm tra cập nhật: " + ex.Message);
                        NotifyCheckCompleted(new UpdateCheckResult
                        {
                            Success = false,
                            Message = "Không thể kiểm tra cập nhật: " + ex.Message
                        });
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _checking, 0);
                }
            });
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RTL_OSVERSIONINFOEX
        {
            public int dwOSVersionInfoSize;
            public uint dwMajorVersion;
            public uint dwMinorVersion;
            public uint dwBuildNumber;
            public uint dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public ushort wServicePackMajor;
            public ushort wServicePackMinor;
            public ushort wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
        private static extern int RtlGetVersion(ref RTL_OSVERSIONINFOEX versionInfo);

        private static int _tlsRetrySeq = 0;

        public static Version GetRealWindowsVersion()
        {
            try
            {
                RTL_OSVERSIONINFOEX info = new RTL_OSVERSIONINFOEX();
                info.dwOSVersionInfoSize = Marshal.SizeOf(typeof(RTL_OSVERSIONINFOEX));
                if (RtlGetVersion(ref info) == 0 && info.dwMajorVersion > 0)
                {
                    return new Version(
                        unchecked((int)info.dwMajorVersion),
                        unchecked((int)info.dwMinorVersion),
                        unchecked((int)info.dwBuildNumber));
                }
            }
            catch { }
            try
            {
                return Environment.OSVersion.Version;
            }
            catch
            {
                return new Version(6, 1, 7601);
            }
        }

        public static SecurityProtocolType ComputeTargetSecurityProtocol(Version osVersion, SecurityProtocolType current)
        {
            const SecurityProtocolType Tls12Protocol = (SecurityProtocolType)3072;
            // On Windows 7/8/8.1 (major < 10), SystemDefault or TLS 1.3 breaks Schannel handshakes;
            // force explicit TLS 1.2 only.
            if (osVersion != null && osVersion.Major < 10)
            {
                return Tls12Protocol;
            }
            if (current == SecurityProtocolType.SystemDefault)
            {
                return SecurityProtocolType.SystemDefault;
            }
            return current | Tls12Protocol;
        }

        public static bool IsTlsChannelError(WebException wex)
        {
            if (wex == null) return false;
            if (wex.Status == WebExceptionStatus.SecureChannelFailure)
                return true;
            string msg = wex.Message ?? "";
            return msg.IndexOf("SSL/TLS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("secure channel", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void EnsureTlsConfigured()
        {
            try
            {
                ServicePointManager.Expect100Continue = false;
                if (ServicePointManager.DefaultConnectionLimit < 8)
                    ServicePointManager.DefaultConnectionLimit = 8;
            }
            catch { }
            try
            {
                SecurityProtocolType target = ComputeTargetSecurityProtocol(
                    GetRealWindowsVersion(),
                    ServicePointManager.SecurityProtocol);
                if (ServicePointManager.SecurityProtocol != target)
                    ServicePointManager.SecurityProtocol = target;
            }
            catch { }
        }

        public static string AppendCacheBuster(string url, long unixSeconds)
        {
            if (string.IsNullOrWhiteSpace(url))
                return url ?? "";
            if (url.IndexOf("sig=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                url.IndexOf("jwt=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                url.IndexOf("X-Amz-Signature", StringComparison.OrdinalIgnoreCase) >= 0 ||
                url.IndexOf("_ts=", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return url;
            }
            return url + (url.IndexOf('?') >= 0 ? "&_ts=" : "?_ts=") + unixSeconds;
        }

        public static bool ShouldFallbackToGithubApi(string manifestUrl, bool isHttp404, bool isDnsFailure, string fetchErr, bool userInitiated)
        {
            if (string.IsNullOrEmpty(manifestUrl) ||
                manifestUrl.IndexOf("github.com/bscongluanbui/HisHotkey", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }
            if (isDnsFailure)
                return false;
            return isHttp404 || string.IsNullOrEmpty(fetchErr) || userInitiated;
        }

        private void CheckAndStageWorker(bool userInitiated)
        {
            EnsureTlsConfigured();

            string manifestUrl = (_config != null && !string.IsNullOrWhiteSpace(_config.UpdateManifestUrl))
                ? _config.UpdateManifestUrl.Trim()
                : AppConfig.DefaultUpdateManifestUrl;

            int timeoutMs = userInitiated ? ManualManifestTimeoutMs : BackgroundManifestTimeoutMs;
            long unixSec = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            string requestUrl = AppendCacheBuster(manifestUrl, unixSec);

            UpdateManifest manifest = null;
            string fetchErr = "";
            bool isHttp404 = false;
            bool isDnsFailure = false;
            bool isTimeout = false;
            bool isTlsError = false;

            try
            {
                string json = DownloadStringWithTimeout(requestUrl, timeoutMs, false);
                manifest = ParseManifestJson(json);
            }
            catch (WebException wex)
            {
                fetchErr = wex.Message;
                if (wex.Status == WebExceptionStatus.NameResolutionFailure)
                    isDnsFailure = true;
                if (wex.Status == WebExceptionStatus.Timeout)
                    isTimeout = true;
                if (IsTlsChannelError(wex))
                    isTlsError = true;
                try
                {
                    using (HttpWebResponse httpResp = wex.Response as HttpWebResponse)
                    {
                        if (httpResp != null && httpResp.StatusCode == HttpStatusCode.NotFound)
                            isHttp404 = true;
                    }
                    if (wex.Response != null)
                        wex.Response.Close();
                }
                catch { }
            }
            catch (Exception ex)
            {
                fetchErr = ex.Message;
            }

            if (manifest == null && userInitiated && !_disposed && isTimeout)
            {
                Thread.Sleep(300);
                if (!_disposed)
                {
                    try
                    {
                        string retryJson = DownloadStringWithTimeout(AppendCacheBuster(manifestUrl, unixSec + 1), timeoutMs, true);
                        manifest = ParseManifestJson(retryJson);
                    }
                    catch (WebException wexRetry)
                    {
                        if (wexRetry.Status == WebExceptionStatus.NameResolutionFailure)
                            isDnsFailure = true;
                        if (IsTlsChannelError(wexRetry))
                            isTlsError = true;
                        try
                        {
                            using (HttpWebResponse httpRetry = wexRetry.Response as HttpWebResponse)
                            {
                                if (httpRetry != null && httpRetry.StatusCode == HttpStatusCode.NotFound)
                                    isHttp404 = true;
                            }
                            if (wexRetry.Response != null)
                                wexRetry.Response.Close();
                        }
                        catch { }
                    }
                    catch { }
                }
            }

            if (manifest == null && !_disposed &&
                ShouldFallbackToGithubApi(manifestUrl, isHttp404, isDnsFailure, fetchErr, userInitiated))
            {
                try
                {
                    string apiJson = DownloadStringWithTimeout(AppConfig.DefaultGithubReleasesApiUrl, timeoutMs, false);
                    manifest = ParseGithubReleaseJson(apiJson);
                }
                catch (WebException wexApi)
                {
                    if (IsTlsChannelError(wexApi))
                        isTlsError = true;
                    try { if (wexApi.Response != null) wexApi.Response.Close(); } catch { }
                    if (string.IsNullOrEmpty(fetchErr)) fetchErr = wexApi.Message;
                }
                catch (Exception exApi)
                {
                    if (string.IsNullOrEmpty(fetchErr)) fetchErr = exApi.Message;
                }
            }

            if (manifest == null)
            {
                if (userInitiated)
                {
                    string msg;
                    if (isTimeout)
                        msg = "Không kết nối được server cập nhật (quá thời gian chờ — vui lòng thử lại sau ít giây)";
                    else if (isTlsError)
                        msg = "Lỗi SSL/TLS khi kết nối GitHub — nếu đang dùng Windows 7, vui lòng đảm bảo đã cài bản vá KB3140245 để hỗ trợ TLS 1.2.";
                    else if (string.IsNullOrEmpty(fetchErr))
                        msg = "Không đọc được thông tin phiên bản từ server.";
                    else
                        msg = "Không kết nối được server cập nhật (" + fetchErr + ")";
                    Log(msg);
                    NotifyCheckCompleted(new UpdateCheckResult
                    {
                        Success = false,
                        Message = msg
                    });
                }
                return;
            }

            string cleanLatest = manifest.version.Trim();
            if (cleanLatest.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                cleanLatest = cleanLatest.Substring(1).Trim();

            if (!IsNewerVersion(manifest.version, CurrentVersion))
            {
                if (userInitiated)
                {
                    string msg = "Đang dùng bản mới nhất (v" + CurrentVersionString + ").";
                    Log(msg);
                    NotifyCheckCompleted(new UpdateCheckResult
                    {
                        Success = true,
                        UpdateAvailable = false,
                        LatestVersion = cleanLatest,
                        Message = msg
                    });
                }
                return;
            }

            PendingUpdateMetadata curStaged = StagedUpdate;
            if (curStaged != null)
            {
                Version stagedVer;
                if (TryParseVersion(curStaged.version, out stagedVer) && !IsNewerVersion(manifest.version, stagedVer) &&
                    VerifyStagedFile(StagedExePath, curStaged.sha256))
                {
                    NotifyCheckCompleted(new UpdateCheckResult
                    {
                        Success = true,
                        UpdateAvailable = true,
                        StagedReady = true,
                        LatestVersion = curStaged.version,
                        ReleaseNotes = curStaged.releaseNotes,
                        Message = "Đã tải sẵn v" + curStaged.version + " — mở lại app để áp dụng."
                    });
                    return;
                }
            }

            if (!IsAllowedDownloadUrl(manifest.downloadUrl))
            {
                if (userInitiated)
                {
                    NotifyCheckCompleted(new UpdateCheckResult
                    {
                        Success = false,
                        Message = "URL tải bản cập nhật không hợp lệ (chỉ chấp nhận HTTPS)."
                    });
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(manifest.sha256))
            {
                Log("Từ chối bản cập nhật v" + cleanLatest + " vì thiếu mã kiểm tra SHA-256.");
                if (userInitiated)
                {
                    NotifyCheckCompleted(new UpdateCheckResult
                    {
                        Success = false,
                        Message = "Bản cập nhật thiếu mã kiểm tra SHA-256 nên đã bị từ chối vì lý do an toàn."
                    });
                }
                return;
            }

            Log("Phát hiện phiên bản mới v" + cleanLatest + " → đang tải ngầm...");
            if (!Directory.Exists(UpdatesDir))
                Directory.CreateDirectory(UpdatesDir);

            string partPath = StagedExePath + ".part";
            try
            {
                if (File.Exists(partPath)) File.Delete(partPath);
                try
                {
                    DownloadFileWithTimeout(manifest.downloadUrl, partPath, DownloadTimeoutMs, delegate { return _disposed; });
                }
                catch (WebException wexDl)
                {
                    try { if (wexDl.Response != null) wexDl.Response.Close(); } catch { }
                    if (wexDl.Status == WebExceptionStatus.Timeout && !_disposed)
                    {
                        Thread.Sleep(500);
                        if (_disposed) throw new OperationCanceledException("Updater disposed.");
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        DownloadFileWithTimeout(manifest.downloadUrl, partPath, DownloadTimeoutMs, delegate { return _disposed; });
                    }
                    else
                    {
                        throw;
                    }
                }

                if (!VerifyStagedFile(partPath, manifest.sha256))
                {
                    try { File.Delete(partPath); } catch { }
                    string errMsg = "Tệp cập nhật v" + cleanLatest + " không vượt qua kiểm tra SHA-256 / PE.";
                    Log(errMsg);
                    if (userInitiated)
                    {
                        NotifyCheckCompleted(new UpdateCheckResult
                        {
                            Success = false,
                            UpdateAvailable = true,
                            LatestVersion = cleanLatest,
                            Message = errMsg
                        });
                    }
                    return;
                }

                string actualSha = ComputeFileSha256(partPath);
                if (File.Exists(StagedExePath))
                    File.Delete(StagedExePath);
                File.Move(partPath, StagedExePath);

                PendingUpdateMetadata meta = new PendingUpdateMetadata
                {
                    version = cleanLatest,
                    sha256 = actualSha,
                    releaseNotes = manifest.releaseNotes ?? "",
                    stagedAtUtc = DateTime.UtcNow.ToString("o")
                };

                JavaScriptSerializer ser = new JavaScriptSerializer();
                string metaJson = ser.Serialize(meta);
                string metaTmp = PendingMetaPath + ".tmp";
                File.WriteAllText(metaTmp, metaJson, Encoding.UTF8);
                if (File.Exists(PendingMetaPath))
                {
                    try { File.Replace(metaTmp, PendingMetaPath, null, true); }
                    catch
                    {
                        File.Copy(metaTmp, PendingMetaPath, true);
                        try { File.Delete(metaTmp); } catch { }
                    }
                }
                else
                {
                    File.Move(metaTmp, PendingMetaPath);
                }

                lock (_stateLock)
                {
                    _stagedUpdate = meta;
                }

                string okMsg = "Đã tải sẵn bản cập nhật v" + cleanLatest + " — sẽ tự áp dụng khi mở lại phần mềm.";
                Log(okMsg);
                NotifyUpdateStaged(meta);
                NotifyCheckCompleted(new UpdateCheckResult
                {
                    Success = true,
                    UpdateAvailable = true,
                    StagedReady = true,
                    LatestVersion = cleanLatest,
                    ReleaseNotes = meta.releaseNotes,
                    Message = okMsg
                });
            }
            catch (Exception ex)
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                string msg = "Lỗi tải bản cập nhật v" + cleanLatest + ": " + ex.Message;
                Log(msg);
                if (userInitiated)
                {
                    NotifyCheckCompleted(new UpdateCheckResult
                    {
                        Success = false,
                        UpdateAvailable = true,
                        LatestVersion = cleanLatest,
                        Message = msg
                    });
                }
            }
        }

        private static string DownloadStringWithTimeout(string url, int timeoutMs)
        {
            return DownloadStringWithTimeout(url, timeoutMs, false);
        }

        private static string DownloadStringWithTimeout(string url, int timeoutMs, bool bypassProxy)
        {
            try
            {
                return DownloadStringOnce(url, timeoutMs, bypassProxy, null);
            }
            catch (WebException wex)
            {
                if (!IsTlsChannelError(wex))
                    throw;
                try { if (wex.Response != null) wex.Response.Close(); } catch { }
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
                string grp = "HisUpdater_Tls12_" + Interlocked.Increment(ref _tlsRetrySeq);
                return DownloadStringOnce(url, timeoutMs, bypassProxy, grp);
            }
        }

        private static string DownloadStringOnce(string url, int timeoutMs, bool bypassProxy, string connectionGroupName)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (bypassProxy)
                req.Proxy = null;
            if (!string.IsNullOrEmpty(connectionGroupName))
            {
                req.ConnectionGroupName = connectionGroupName;
                req.KeepAlive = false;
            }
            req.UserAgent = "HisHotkey/" + CurrentVersionString;
            req.Accept = "application/json, text/plain, */*";

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        private static void DownloadFileWithTimeout(string url, string destinationPath, int timeoutMs, Func<bool> isCancelled)
        {
            try
            {
                DownloadFileOnce(url, destinationPath, timeoutMs, isCancelled, null);
            }
            catch (WebException wex)
            {
                if (!IsTlsChannelError(wex))
                    throw;
                try { if (wex.Response != null) wex.Response.Close(); } catch { }
                try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
                try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
                string grp = "HisUpdater_Tls12_" + Interlocked.Increment(ref _tlsRetrySeq);
                DownloadFileOnce(url, destinationPath, timeoutMs, isCancelled, grp);
            }
        }

        private static void DownloadFileOnce(string url, string destinationPath, int timeoutMs, Func<bool> isCancelled, string connectionGroupName)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = true;
            req.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
            if (!string.IsNullOrEmpty(connectionGroupName))
            {
                req.ConnectionGroupName = connectionGroupName;
                req.KeepAlive = false;
            }
            req.UserAgent = "HisHotkey/" + CurrentVersionString;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream src = resp.GetResponseStream())
            using (FileStream dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buf = new byte[16384];
                int read;
                long total = 0;
                while ((read = src.Read(buf, 0, buf.Length)) > 0)
                {
                    if (isCancelled != null && isCancelled())
                        throw new OperationCanceledException("Updater disposed.");
                    total += read;
                    if (total > MaxExeSizeBytes)
                        throw new InvalidOperationException("Kích thước tệp cập nhật vượt quá giới hạn cho phép.");
                    dst.Write(buf, 0, read);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
    }
}
