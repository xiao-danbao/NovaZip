using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NovaZip
{
    /// <summary>GitHub Releases 中的一个可安装版本。</summary>
    internal sealed class UpdateInfo
    {
        public Version Version = new(0, 0);
        public string TagName = "";
        public string Notes = "";
        public string FileName = "";
        public string DownloadUrl = "";
        public string Sha256Url = "";
        public long Size;
        public bool Prerelease;
        public DateTime PublishedAt;

        /// <summary>下拉框里显示的文字：1.5.0 · 最新 / 1.4.9 · 当前版本。</summary>
        public string DisplayText
        {
            get
            {
                var text = Version.ToString(3);
                if (Prerelease) text += " · 预览";
                if (Version == UpdateService.CurrentVersion) text += " · 当前版本";
                else if (Version > UpdateService.CurrentVersion) text += " · 可升级";
                else text += " · 旧版本";
                return text;
            }
        }

        public override string ToString() => DisplayText;
    }

    /// <summary>
    /// 软件更新：检查 GitHub Releases、下载安装包并按 SHA-256 校验、退出后覆盖重启。
    /// 发布时需把 NovaZip-&lt;版本&gt;-win-x64.exe 与同名 .sha256 一起上传到 Releases。
    /// </summary>
    internal static class UpdateService
    {
        // 更新源仓库：Releases 需上传 NovaZip-<版本>-win-x64.exe 与同名 .sha256
        private const string RepoOwner = "xiao-danbao";
        private const string RepoName = "NovaZip";

        private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>
        /// 当前程序版本，统一成三段（1.5.0）。
        /// 程序集里是 1.5.0.0，而 tag 解析出来是 1.5.0；Version 会把未指定的第四段当成 -1，
        /// 直接比较会认为两者不相等，导致「当前版本」被标成旧版本。
        /// </summary>
        public static Version CurrentVersion
        {
            get
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0);
                return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
            }
        }

        public static string CurrentVersionText => CurrentVersion.ToString(3);

        public static bool IsConfigured =>
            !RepoOwner.Contains("TODO", StringComparison.OrdinalIgnoreCase) &&
            !RepoName.Contains("TODO", StringComparison.OrdinalIgnoreCase);

        /// <summary>查询最新版本；已是最新时返回 null。</summary>
        public static async Task<UpdateInfo?> CheckAsync(CancellationToken token = default)
        {
            var releases = await GetReleasesAsync(token);
            var current = CurrentVersion;

            UpdateInfo? best = null;
            foreach (var release in releases)
            {
                if (release.Version <= current) continue;
                if (best == null || release.Version > best.Version) best = release;
            }

            return best;
        }

        /// <summary>
        /// 拉取所有可安装版本（新→旧）。更新界面用它做「选择版本」，因此包含当前版本与历史版本。
        /// </summary>
        public static async Task<List<UpdateInfo>> GetReleasesAsync(CancellationToken token = default)
        {
            if (!IsConfigured)
                throw new InvalidOperationException("更新源尚未配置");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));

            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases?per_page=100");
            request.Headers.UserAgent.ParseAdd("NovaZip-Updater");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"更新服务器返回 {(int)response.StatusCode}");

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);

            var result = new List<UpdateInfo>();

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var root in doc.RootElement.EnumerateArray())
            {
                try
                {
                    if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                        continue;

                    var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() ?? "" : "";
                    var version = ParseVersion(tag);
                    if (version.Major == 0) continue;

                    var assets = new Dictionary<string, (string Url, long Size)>(StringComparer.OrdinalIgnoreCase);
                    if (root.TryGetProperty("assets", out var assetArray))
                    {
                        foreach (var asset in assetArray.EnumerateArray())
                        {
                            var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "";
                            var url = asset.TryGetProperty("browser_download_url", out var urlElement)
                                ? urlElement.GetString() ?? "" : "";
                            var size = asset.TryGetProperty("size", out var sizeElement) ? sizeElement.GetInt64() : 0;
                            if (name.Length > 0 && url.Length > 0) assets[name] = (url, size);
                        }
                    }

                    // 优先 win-x64 单文件包，其次任意 exe
                    string? exeName = null;
                    foreach (var name in assets.Keys)
                    {
                        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                        // 安装器也在 Releases 里，应用内更新只认主程序 exe
                        if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
                        {
                            exeName = name;
                            break;
                        }

                        exeName ??= name;
                    }

                    if (exeName == null) continue;
                    if (!assets.TryGetValue(exeName + ".sha256", out var shaAsset)) continue;

                    DateTime published = default;
                    if (root.TryGetProperty("published_at", out var publishedElement) &&
                        DateTime.TryParse(publishedElement.GetString(), out var parsed))
                        published = parsed;

                    result.Add(new UpdateInfo
                    {
                        Version = version,
                        TagName = tag,
                        Notes = root.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() ?? "" : "",
                        FileName = exeName,
                        DownloadUrl = assets[exeName].Url,
                        Size = assets[exeName].Size,
                        Sha256Url = shaAsset.Url,
                        Prerelease = root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True,
                        PublishedAt = published
                    });
                }
                catch
                {
                    // 单个版本解析失败时跳过，不影响其它版本
                }
            }

            result.Sort((a, b) => b.Version.CompareTo(a.Version));
            return result;
        }

        /// <summary>下载安装包并校验 SHA-256，返回本地文件路径。</summary>
        public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress,
            CancellationToken token = default)
        {
            var dir = Path.Combine(Path.GetTempPath(), "NovaZipUpdate");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, info.FileName);

            using (var response = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? info.Size;

                await using var source = await response.Content.ReadAsStreamAsync(token);
                await using var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, token)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), token);
                    received += read;
                    if (total > 0) progress?.Report((double)received / total);
                }
            }

            try
            {
                await VerifyAsync(info, target, token);
            }
            catch
            {
                TryDelete(target);
                throw;
            }

            return target;
        }

        private static async Task VerifyAsync(UpdateInfo info, string path, CancellationToken token)
        {
            var expectedText = await Http.GetStringAsync(info.Sha256Url, token);
            var expected = ExtractHash(expectedText);
            if (expected.Length != 64)
                throw new InvalidOperationException("校验文件格式不正确");

            string actual;
            await using (var stream = File.OpenRead(path))
            {
                var hash = await SHA256.HashDataAsync(stream, token);
                actual = Convert.ToHexString(hash);
            }

            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("安装包校验失败，已中止更新");
        }

        /// <summary>从 “&lt;hash&gt;  NovaZip-x.y.z-win-x64.exe” 或纯 hash 中取出 64 位十六进制串。</summary>
        private static string ExtractHash(string text)
        {
            foreach (var token in text.Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length == 64 && IsHex(token)) return token;
            }

            return "";
        }

        private static bool IsHex(string value)
        {
            foreach (var ch in value)
            {
                if (!Uri.IsHexDigit(ch)) return false;
            }

            return true;
        }

        /// <summary>
        /// 生成等待本进程退出 → 覆盖 exe → 重新启动的批处理并执行。
        /// 批处理只含 ASCII 并通过参数传入路径，避免中文路径的编码问题。
        /// </summary>
        public static void ApplyAndRestart(UpdateInfo info, string downloadedExe)
        {
            var current = Environment.ProcessPath;
            if (string.IsNullOrEmpty(current) || !File.Exists(current))
                throw new InvalidOperationException("无法定位当前程序文件");
            if (!File.Exists(downloadedExe))
                throw new InvalidOperationException("安装包不存在，请重新下载");

            // 新版更新日志先落盘，新版本首次启动时替换旧文件，本地文案与版本保持一致
            InstallMetadata.StageChangelog(info.Notes);

            var dir = Path.GetDirectoryName(downloadedExe) ?? Path.GetTempPath();
            var script = Path.Combine(dir, "apply-update.cmd");

            File.WriteAllText(script, """
@echo off
setlocal
set "TARGET=%~1"
set "SOURCE=%~2"
set "OLDPID=%~3"
:wait
tasklist /FI "PID eq %OLDPID%" 2>nul | find "%OLDPID%" >nul
if not errorlevel 1 (
  timeout /t 1 /nobreak >nul
  goto wait
)
for /l %%i in (1,1,30) do (
  copy /y "%SOURCE%" "%TARGET%" >nul 2>nul
  if not errorlevel 1 goto relaunch
  timeout /t 1 /nobreak >nul
)
:relaunch
start "" "%TARGET%"
timeout /t 3 /nobreak >nul
del "%SOURCE%" >nul 2>nul
(goto) 2>nul & del "%~f0"
""", new UTF8Encoding(false));

            var arguments = $"/c \"\"{script}\" \"{current}\" \"{downloadedExe}\" {Environment.ProcessId}\"";
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = dir
            });
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // 删除失败时保留临时文件，不影响错误提示
            }
        }

        /// <summary>支持 v1.4.1 / 1.4.1-beta 等 tag，取前面的数字部分。</summary>
        private static Version ParseVersion(string text)
        {
            var builder = new StringBuilder();
            foreach (var ch in text.Trim().TrimStart('v', 'V'))
            {
                if (char.IsDigit(ch) || ch == '.') builder.Append(ch);
                else break;
            }

            return Version.TryParse(builder.ToString().Trim('.'), out var version) ? version : new Version(0, 0);
        }
    }
}
