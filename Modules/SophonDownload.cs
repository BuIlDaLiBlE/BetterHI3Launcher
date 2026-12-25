using Hi3Helper.Sophon;
using BetterHI3Launcher.Utility.Json;
using Hi3Helper.Sophon.Structs;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows.Shell;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Windows;

namespace BetterHI3Launcher
{
    public partial class MainWindow
    {
        private string sophonBuildUrl, sophonPreloadUrl, sophonPatchUrl, sophonPreloadPatchUrl, sophonPreloadVersion;
        private static string BuildEndpoint(Uri branchUrl, JToken branch, string method)
        {
            var query = HttpUtility.ParseQueryString("");
            foreach (var key in new[] { "package_id", "password", "branch", "tag" })
                if (branch[key] != null) query[key] = (string)branch[key];
            var downloadHost = branchUrl.Host.EndsWith(".mihoyo.com", StringComparison.OrdinalIgnoreCase)
                ? "api-takumi.mihoyo.com"
                : "sg-public-api.hoyoverse.com";
            return new UriBuilder(Uri.UriSchemeHttps, downloadHost) {
                Path = "/downloader/sophon_chunk/api/" + method, Query = query.ToString()
            }.Uri.ToString();
        }

        private string CacheDirectory(string version)
        {
            if (string.IsNullOrEmpty(version) || version.Any(c => !char.IsDigit(c) && c != '.'))
                throw new InvalidDataException("Invalid Sophon version");
            return Path.Combine(GameInstallPath, ".sophon-cache", "v" + version);
        }

        private string PreloadMarker() => Path.Combine(CacheDirectory(sophonPreloadVersion), "complete");
        private bool SophonPreloadAvailable => !string.IsNullOrEmpty(sophonPreloadUrl);

        private void FetchSophonMetadata(string resourceUrl)
        {
            var branchUrl = new UriBuilder(resourceUrl);
            branchUrl.Path = branchUrl.Path.Substring(0, branchUrl.Path.LastIndexOf('/') + 1) + "getGameBranches";
            using (var client = new HttpClient())
            {
                var response = JObject.Parse(client.GetStringAsync(branchUrl.Uri).GetAwaiter().GetResult());
                if ((int?)response["retcode"] != 0) throw new HttpRequestException("Sophon branch API: " + response["message"]);
                var branches = (JArray)response["data"]["game_branches"];
                var branch = branches.FirstOrDefault(x => ((string)x["game"]?["biz"] ?? "").Contains("bh3"));
                if (branch == null) throw new InvalidDataException("Honkai Impact 3rd branch not found");
                var main = branch["main"];
                sophonBuildUrl = BuildEndpoint(branchUrl.Uri, main, "getBuild");
                sophonPatchUrl = BuildEndpoint(branchUrl.Uri, main, "getPatch");
                sophonPreloadUrl = sophonPreloadPatchUrl = sophonPreloadVersion = null;
                var preload = branch["pre_download"];
                if (preload != null && preload.Type == JTokenType.Object && !string.IsNullOrEmpty((string)preload["tag"]))
                {
                    sophonPreloadVersion = (string)preload["tag"];
                    sophonPreloadUrl = BuildEndpoint(branchUrl.Uri, preload, "getBuild");
                    sophonPreloadPatchUrl = BuildEndpoint(branchUrl.Uri, preload, "getPatch");
                }
                var pair = Task.Run(() => SophonManifest.CreateSophonChunkManifestInfoPair(client, sophonBuildUrl, "game", CancellationToken.None)).GetAwaiter().GetResult();
                if (!pair.IsFound) throw new InvalidDataException("Sophon game manifest not found: " + pair.ReturnMessage);
                var identities = pair.OtherSophonBuildData.ManifestIdentityList;
                long size = identities.Sum(x => x.ChunkInfo.CompressedSize);
                long expanded = identities.Sum(x => x.ChunkInfo.UncompressedSize);
                var packageData = new JObject {
                    ["game"] = branch["game"].DeepClone(),
                    ["main"] = new JObject { ["major"] = new JObject { ["version"] = (string)main["tag"],
                        ["game_pkgs"] = new JArray(new JObject { ["size"] = size, ["decompressed_size"] = expanded }) }, ["patches"] = new JArray() },
                    ["pre_download"] = new JObject { ["major"] = sophonPreloadVersion == null ? (JToken)JValue.CreateNull() : new JObject { ["version"] = sophonPreloadVersion } }
                };
                HYPGamePackageData = DynamicJson.Parse(packageData.ToString());
                GameArchiveName = ".sophon-download";
                Dispatcher.Invoke(() => { GameNameText.Text = GameFullName; GameVersionText.Text = (string)main["tag"]; });
            }
        }

        private static bool SophonFileMatches(string path, SophonAsset asset) =>
            SophonFileMatches(path, asset.AssetSize, asset.AssetHash);

        private static bool SophonFileMatches(string path, long size, string hash)
        {
            if (!File.Exists(path) || new FileInfo(path).Length != size || string.IsNullOrEmpty(hash)) return false;
            using (var stream = File.OpenRead(path))
            using (var md5 = MD5.Create())
                return string.Equals(BitConverter.ToString(md5.ComputeHash(stream)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase);
        }

        private static string SafeAssetPath(string root, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Empty asset path");
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string path = Path.GetFullPath(Path.Combine(root, name));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unsafe asset path");
            return path;
        }

        private static async Task FetchAsset(HttpClient client, SophonAsset asset, string destination, CancellationToken ct, Action<long> transfer)
        {
            if (SophonFileMatches(destination, asset)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string temp = destination + ".sophon-part";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
                await asset.WriteToStreamAsync(client, stream, downloadInfoDelegate: (read, written) => transfer(read), token: ct);
            if (!SophonFileMatches(temp, asset)) throw new InvalidDataException("Sophon checksum mismatch: " + asset.AssetName);
            ct.ThrowIfCancellationRequested();
            if (File.Exists(destination)) File.Replace(temp, destination, null); else File.Move(temp, destination);
        }

        private async Task RunSophon(string url, string patchUrl, string targetVersion, string sourceVersion, bool preload, CancellationToken ct)
        {
            var root = GameInstallPath;
            var cache = CacheDirectory(targetVersion);
            var patches = Path.Combine(cache, "patches");
            var staging = Path.Combine(cache, "files");
            Directory.CreateDirectory(patches);
            Directory.CreateDirectory(staging);
            using (var client = new HttpClient(new HttpClientHandler { MaxConnectionsPerServer = 16 }))
            {
                client.Timeout = TimeSpan.FromMinutes(10);
                var pair = await SophonManifest.CreateSophonChunkManifestInfoPair(client, url, "game", ct);
                if (!pair.IsFound || pair.OtherSophonBuildData == null) throw new InvalidDataException(pair.ReturnMessage);
                var fields = pair.OtherSophonBuildData.ManifestIdentityList;
                var currentNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var cleanup = new List<Tuple<SophonChunkManifestInfoPair, SophonChunkManifestInfoPair>>();
                long total = fields.Sum(x => x.ChunkInfo.UncompressedSize), completed = 0, transferred = 0;
                var watch = Stopwatch.StartNew();
                long last = -250;
                Action report = () =>
                {
                    long now = watch.ElapsedMilliseconds;
                    if (now - Interlocked.Read(ref last) < 250) return;
                    Interlocked.Exchange(ref last, now);
                    long done = Interlocked.Read(ref completed);
                    long speed = (long)(Interlocked.Read(ref transferred) / Math.Max(1, watch.Elapsed.TotalSeconds));
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ct.IsCancellationRequested) return;
                        double fraction = Math.Min(1, (double)done / Math.Max(1, total));
                        TaskbarItemInfo.ProgressValue = fraction;
                        string amount = $"{BpUtility.ToBytesCount(done)}/{BpUtility.ToBytesCount(total)}";
                        if (preload)
                        {
                            PreloadCircleProgressBar.Value = fraction;
                            PreloadBottomText.Text = $"{fraction:P2}";
                            PreloadStatusTopRightText.Text = amount;
                            PreloadStatusBottomRightText.Text = BpUtility.ToBytesCount(speed) + "/s";
                        }
                        else
                        {
                            DownloadProgressBar.Value = fraction;
                            DownloadProgressText.Text = $"{fraction:P2} ({amount})";
                            DownloadSpeedText.Text = BpUtility.ToBytesCount(speed) + "/s";
                            DownloadETAText.Text = speed > 0 ? TimeSpan.FromSeconds(Math.Max(0, total - done) / speed).ToString() : "--";
                        }
                    }));
                };
                Action<long> transfer = n => { Interlocked.Add(ref transferred, n); report(); };
                foreach (var field in fields)
                {
                    ct.ThrowIfCancellationRequested();
                    var manifest = pair.GetOtherManifestInfoPair(field.MatchingField);
                    SophonChunkManifestInfoPair patch = null;
                    if (!string.IsNullOrEmpty(sourceVersion) && sourceVersion != targetVersion)
                    {
                        try
                        {
                            var candidate = await SophonPatch.CreateSophonChunkManifestInfoPair(client, patchUrl, sourceVersion, field.MatchingField, ct);
                            if (candidate.IsFound && candidate.OtherSophonPatchData.TagName == targetVersion) patch = candidate;
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
                        { Log("Sophon delta unavailable; downloading missing assets: " + ex.Message, true, 2); }
                    }
                    if (patch != null) cleanup.Add(Tuple.Create(patch, manifest));
                    var delta = new Dictionary<string, SophonPatchAsset>(StringComparer.OrdinalIgnoreCase);
                    if (patch != null)
                    {
                        try
                        {
                            await foreach (var item in SophonPatch.EnumerateUpdateAsync(client, patch, manifest, sourceVersion, null, ct))
                                if (item.PatchMethod == SophonPatchMethod.Patch || item.PatchMethod == SophonPatchMethod.CopyOver)
                                    delta[item.TargetFilePath] = item;
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
                        { delta.Clear(); Log("Sophon delta manifest unavailable: " + ex.Message, true, 2); }
                    }
                    await foreach (var asset in SophonManifest.EnumerateAsync(client, manifest, null, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (asset.IsDirectory) continue;
                        currentNames.Add(asset.AssetName.Replace('/', '\\'));
                        string path = SafeAssetPath(root, asset.AssetName);
                        string staged = SafeAssetPath(staging, asset.AssetName);
                        if (!SophonFileMatches(path, asset))
                        {
                            bool patched = false;
                            if (!SophonFileMatches(staged, asset) && delta.TryGetValue(asset.AssetName, out var item))
                            {
                                try
                                {
                                    SafeAssetPath(root, item.TargetFilePath);
                                    if (!string.IsNullOrEmpty(item.OriginalFilePath)) SafeAssetPath(root, item.OriginalFilePath);
                                    // Preloading downloads only patch data. Applying is deferred until release.
                                    bool sourceValid = item.PatchMethod != SophonPatchMethod.Patch ||
                                        (!string.IsNullOrEmpty(item.OriginalFilePath) &&
                                         SophonFileMatches(SafeAssetPath(root, item.OriginalFilePath), item.OriginalFileSize, item.OriginalFileHash));
                                    if (sourceValid && await item.DownloadPatchAsync(client, root, patches, true, transfer, null, ct))
                                    {
                                        if (preload) patched = true;
                                        else
                                        {
                                            await item.ApplyPatchUpdateAsync(client, root, patches, false, transfer, null, null, ct);
                                            patched = SophonFileMatches(path, asset);
                                        }
                                    }
                                }
                                catch (Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
                                { Log("Sophon patch fallback: " + ex.Message, true, 2); }
                            }
                            if (!patched)
                            {
                                await FetchAsset(client, asset, staged, ct, transfer);
                                if (!preload)
                                {
                                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                                    ct.ThrowIfCancellationRequested();
                                    if (File.Exists(path)) File.Replace(staged, path, null); else File.Move(staged, path);
                                    if (!SophonFileMatches(path, asset)) throw new InvalidDataException("Invalid installed file: " + asset.AssetName);
                                }
                            }
                        }
                        Interlocked.Add(ref completed, asset.AssetSize);
                        report();
                    }
                }
                // Remove only explicitly obsolete, still-unmodified files, after all target manifests succeed.
                if (!preload)
                {
                    foreach (var entry in cleanup)
                    {
                        try
                        {
                            await foreach (var item in SophonPatch.EnumerateRemovableAsync(client, entry.Item1, entry.Item2, sourceVersion, currentNames, ct))
                            {
                                ct.ThrowIfCancellationRequested();
                                if (currentNames.Contains(item.OriginalFilePath.Replace('/', '\\'))) continue;
                                string obsolete = SafeAssetPath(root, item.OriginalFilePath);
                                if (SophonFileMatches(obsolete, item.OriginalFileSize, item.OriginalFileHash)) File.Delete(obsolete);
                            }
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
                        { Log("Sophon obsolete-file cleanup skipped: " + ex.Message, true, 2); }
                    }
                }
            }
            ct.ThrowIfCancellationRequested();
            if (preload) File.WriteAllText(Path.Combine(cache, "complete"), sourceVersion ?? "");
        }

        private async Task DownloadGameFile()
        {
            if (httptask != null && !httptask.IsCompleted) return;
            if (Process.GetProcessesByName("BH3").Length != 0)
            {
                new DialogWindow(App.TextStrings["msgbox_game_download_error_title"], "Close the game before updating or repairing.").ShowDialog();
                return;
            }
            string source = LocalVersionInfo?.GameInfo?.Version.ToString();
            string target = HYPGamePackageData["main"]["major"]["version"].ToString();
            PatchDownload = false;
            Status = LauncherStatus.Downloading;
            token = new CancellationTokenSource();
            var ct = token.Token;
            try
            {
                Directory.CreateDirectory(GameInstallPath);
                string cache = CacheDirectory(target);
                Directory.CreateDirectory(cache);
                string sourceMarker = Path.Combine(cache, "source-version");
                if (File.Exists(sourceMarker)) source = File.ReadAllText(sourceMarker);
                else File.WriteAllText(sourceMarker, source ?? "");
                WriteVersionInfo(false, false);
                DownloadProgressBarStackPanel.Visibility = Visibility.Visible;
                ProgressBar.Visibility = Visibility.Collapsed;
                DownloadPauseButton.Visibility = Visibility.Visible;
                DownloadResumeButton.Visibility = Visibility.Collapsed;
                LaunchButton.IsEnabled = true;
                LaunchButton.Content = App.TextStrings["button_cancel"];
                httptask = Task.Run(() => RunSophon(sophonBuildUrl, sophonPatchUrl, target, source, false, ct), ct);
                await httptask;
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(Path.Combine(GameInstallPath, GameExeName))) throw new InvalidDataException("Game executable missing after Sophon download");
                WriteVersionInfo(false, true);
                if (Status == LauncherStatus.Error) return;
                try { Directory.Delete(cache, true); }
                catch (IOException ex) { Log("Sophon cache cleanup: " + ex.Message, true, 2); }
                catch (UnauthorizedAccessException ex) { Log("Sophon cache cleanup: " + ex.Message, true, 2); }
                DownloadProgressBarStackPanel.Visibility = Visibility.Collapsed;
                Log("Sophon installation completed");
                Status = LauncherStatus.Ready;
                GameUpdateCheck();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log("Sophon download failed: " + ex, true, 1);
                DownloadProgressBarStackPanel.Visibility = Visibility.Collapsed;
                Status = LauncherStatus.Ready;
                new DialogWindow(App.TextStrings["msgbox_game_download_error_title"], ex.Message).ShowDialog();
                GameUpdateCheck();
            }
        }

        private async Task StartSophonPreload()
        {
            if (LegacyBoxActive || !SophonPreloadAvailable || PreloadDownload || (httptask != null && !httptask.IsCompleted)) return;
            var source = HYPGamePackageData["main"]["major"]["version"].ToString();
            var target = sophonPreloadVersion;
            var url = sophonPreloadUrl;
            var patch = sophonPreloadPatchUrl;
            var marker = PreloadMarker();
            if (File.Exists(marker)) File.Delete(marker);
            token = new CancellationTokenSource();
            var ct = token.Token;
            PreloadDownload = true;
            Status = LauncherStatus.Preloading;
            PreloadPauseButton.IsEnabled = true;
            try
            {
                httptask = Task.Run(() => RunSophon(url, patch, target, source, true, ct), ct);
                await httptask;
                PreloadDownload = false;
                Status = LauncherStatus.Ready;
                GameUpdateCheck();
            }
            catch (OperationCanceledException)
            {
                PreloadDownload = false;
                PreloadPauseButton.IsEnabled = true;
                PreloadPauseButton.Background = (System.Windows.Media.ImageBrush)Resources["PreloadResumeButton"];
                PreloadBottomText.Text = App.TextStrings["label_paused"];
                TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Paused;
            }
            catch (Exception ex)
            {
                PreloadDownload = false;
                Log("Sophon preload failed: " + ex, true, 1);
                new DialogWindow(App.TextStrings["msgbox_game_download_error_title"], ex.Message).ShowDialog();
                Status = LauncherStatus.Ready;
                GameUpdateCheck();
            }
        }
    }
}
