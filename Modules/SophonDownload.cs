using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Windows;
using System.Windows.Shell;
using BetterHI3Launcher.Utility.Json;
using Hi3Helper.Sophon;
using Hi3Helper.Sophon.Structs;
using Newtonsoft.Json.Linq;

namespace BetterHI3Launcher
{
	public partial class MainWindow
	{
		private string sophonBuildApiUrl, sophonPatchApiUrl, sophonBuildUrl, sophonPatchUrl;
		private string sophonPreloadUrl, sophonPreloadPatchUrl, sophonPreloadVersion;
		private long sophonCompressedSize, sophonDecompressedSize, sophonProgressBytes;

		private static string GetServerKey(HI3Server server)
		{
			switch(server)
			{
				case HI3Server.GLB:
					return "global";
				case HI3Server.SEA:
					return "os";
				case HI3Server.CN:
					return "cn";
				case HI3Server.TW:
					return "tw";
				case HI3Server.KR:
					return "kr";
				case HI3Server.JP:
					return "jp";
				default:
					throw new NotSupportedException("Unsupported server");
			}
		}

		private static string GetSophonBranchUrl(string resourceUrl)
		{
			if(string.IsNullOrEmpty(resourceUrl))
				throw new InvalidDataException("Sophon resource API URL is missing");
			var builder = new UriBuilder(resourceUrl);
			string path = builder.Path;
			int lastSlash = path.LastIndexOf('/');
			string lastSegment = lastSlash >= 0 ? path.Substring(lastSlash + 1) : path;
			if(!string.Equals(lastSegment, "getGameBranches", StringComparison.OrdinalIgnoreCase))
			{
				builder.Path = (lastSlash >= 0 ? path.Substring(0, lastSlash + 1) : "/") + "getGameBranches";
			}
			return builder.Uri.ToString();
		}

		private static string GetSophonMethodUrl(string endpointUrl, string method)
		{
			var builder = new UriBuilder(endpointUrl);
			string path = builder.Path.TrimEnd('/');
			if(!path.EndsWith("/" + method, StringComparison.OrdinalIgnoreCase))
				builder.Path = path + "/" + method;
			return builder.Uri.ToString();
		}

		private static string BuildEndpoint(string endpointUrl, JToken branch)
		{
			var query = HttpUtility.ParseQueryString("");
			foreach(var key in new[] { "package_id", "password", "branch", "tag" })
				if(branch[key] != null) query[key] = (string)branch[key];
			var builder = new UriBuilder(endpointUrl);
			var existingQuery = HttpUtility.ParseQueryString(builder.Query);
			foreach(string key in query.AllKeys)
				existingQuery[key] = query[key];
			builder.Query = existingQuery.ToString();
			return builder.Uri.ToString();
		}

		private void ResolveSophonUrls(out string branchUrl, out string buildUrl, out string patchUrl)
		{
			DynamicJson resourceInfo = OnlineVersionInfo["game_info"]["mirror"]["mihoyo"]["resource_info"];
			DynamicJson mirror = OnlineVersionInfo["game_info"]["mirror"]["mihoyo"];
			string serverKey = GetServerKey(Server);
			DynamicJson resource = resourceInfo[serverKey];
			string branchResource = null, buildResource = null, patchResource = null, apiBase = null;

			if(resource.IsObject)
			{
				branchResource = (string)resource["branch"] ?? (string)resource["get_game_branches"];
				buildResource = (string)resource["build"] ?? (string)resource["get_build"];
				patchResource = (string)resource["patch"] ?? (string)resource["get_patch"];
				apiBase = (string)resource["sophon_api"] ?? (string)resource["api_base"];
				string packagesResource = (string)resource["packages"] ?? (string)resource["resource"] ?? (string)resource["resource_info"];
				if(string.IsNullOrEmpty(branchResource) && !string.IsNullOrEmpty(packagesResource))
					branchResource = GetSophonBranchUrl(packagesResource);
			}
			else
			{
				string resourceUrl = (string)resource;
				if(string.IsNullOrEmpty(resourceUrl))
					throw new InvalidDataException($"Sophon resource API URL is missing for server {serverKey}");
				branchResource = GetSophonBranchUrl(resourceUrl);
			}

			if(string.IsNullOrEmpty(branchResource))
				throw new InvalidDataException("Sophon branch API URL is missing");

			if(string.IsNullOrEmpty(apiBase))
			{
				DynamicJson resourceSophonApi = resourceInfo["sophon_api"];
				if(resourceSophonApi.IsObject)
					apiBase = (string)resourceSophonApi[serverKey];
				else if(resourceSophonApi.IsValue)
					apiBase = (string)resourceSophonApi;
				if(string.IsNullOrEmpty(apiBase))
				{
					DynamicJson mirrorSophonApi = mirror["sophon_api"];
					if(mirrorSophonApi.IsObject)
						apiBase = (string)mirrorSophonApi[serverKey];
					else if(mirrorSophonApi.IsValue)
						apiBase = (string)mirrorSophonApi;
				}
			}

			if(!string.IsNullOrEmpty(apiBase))
			{
				if(string.IsNullOrEmpty(buildResource))
					buildResource = apiBase;
				if(string.IsNullOrEmpty(patchResource))
					patchResource = apiBase;
			}

			if(string.IsNullOrEmpty(buildResource) || string.IsNullOrEmpty(patchResource))
			{
				var branchUri = new Uri(branchResource);
				string fallbackApi = branchUri.Host.EndsWith(".mihoyo.com", StringComparison.OrdinalIgnoreCase)
					? "https://api-takumi.mihoyo.com/downloader/sophon_chunk/api"
					: "https://sg-public-api.hoyoverse.com/downloader/sophon_chunk/api";
				if(string.IsNullOrEmpty(buildResource)) buildResource = fallbackApi;
				if(string.IsNullOrEmpty(patchResource)) patchResource = fallbackApi;
			}

			branchUrl = branchResource;
			buildUrl = GetSophonMethodUrl(buildResource, "getBuild");
			patchUrl = GetSophonMethodUrl(patchResource, "getPatch");
		}

		private string CacheDirectory(string version)
		{
			if(string.IsNullOrEmpty(version) || version.Any(c => !char.IsDigit(c) && c != '.'))
				throw new InvalidDataException("Invalid Sophon version");
			return Path.Combine(GameInstallPath, ".sophon-cache", "v" + version);
		}

		private string PreloadMarker() => Path.Combine(CacheDirectory(sophonPreloadVersion), "complete");
		private bool SophonPreloadAvailable => !string.IsNullOrEmpty(sophonPreloadUrl);

		private void FetchSophonMetadata()
		{
			string branchApiUrl, buildApiUrl, patchApiUrl;
			ResolveSophonUrls(out branchApiUrl, out buildApiUrl, out patchApiUrl);
			sophonBuildApiUrl = buildApiUrl;
			sophonPatchApiUrl = patchApiUrl;

			var branchUrl = new UriBuilder(branchApiUrl);
			using(var client = new HttpClient())
			{
				var response = JObject.Parse(client.GetStringAsync(branchUrl.Uri).GetAwaiter().GetResult());
				if((int?)response["retcode"] != 0) throw new HttpRequestException("Sophon branch API: " + response["message"]);
				var branches = (JArray)response["data"]["game_branches"];
				string gameId = HttpUtility.ParseQueryString(branchUrl.Query)["game_ids[]"];
				var branch = branches.FirstOrDefault(x => !string.IsNullOrEmpty(gameId) && string.Equals((string)x["game"]?["id"], gameId, StringComparison.OrdinalIgnoreCase))
					?? branches.FirstOrDefault(x => ((string)x["game"]?["biz"] ?? "").Contains("bh3"));
				if(branch == null) throw new InvalidDataException("Honkai Impact 3rd branch not found");
				var main = branch["main"];
				sophonBuildUrl = BuildEndpoint(sophonBuildApiUrl, main);
				sophonPatchUrl = BuildEndpoint(sophonPatchApiUrl, main);
				sophonPreloadUrl = sophonPreloadPatchUrl = sophonPreloadVersion = null;
				var preload = branch["pre_download"];
				if(preload != null && preload.Type == JTokenType.Object && !string.IsNullOrEmpty((string)preload["tag"]))
				{
					sophonPreloadVersion = (string)preload["tag"];
					sophonPreloadUrl = BuildEndpoint(sophonBuildApiUrl, preload);
					sophonPreloadPatchUrl = BuildEndpoint(sophonPatchApiUrl, preload);
				}
				var pair = Task.Run(() => SophonManifest.CreateSophonChunkManifestInfoPair(client, sophonBuildUrl, "game", CancellationToken.None)).GetAwaiter().GetResult();
				if(!pair.IsFound || pair.OtherSophonBuildData == null) throw new InvalidDataException("Sophon game manifest not found: " + pair.ReturnMessage);
				var identities = pair.OtherSophonBuildData.ManifestIdentityList;
				sophonCompressedSize = identities.Sum(x => x.ChunkInfo.CompressedSize);
				sophonDecompressedSize = identities.Sum(x => x.ChunkInfo.UncompressedSize);
				var packageData = new JObject {
					["game"] = branch["game"].DeepClone(),
					["main"] = new JObject { ["major"] = new JObject { ["version"] = (string)main["tag"],
						["game_pkgs"] = new JArray(new JObject { ["size"] = sophonCompressedSize, ["decompressed_size"] = sophonDecompressedSize }) }, ["patches"] = new JArray() },
					["pre_download"] = new JObject { ["major"] = sophonPreloadVersion == null ? (JToken)JValue.CreateNull() : new JObject { ["version"] = sophonPreloadVersion } }
				};
				HYPGameSophonData = DynamicJson.Parse(packageData.ToString());
				GameArchiveName = ".sophon-download";
				Dispatcher.Invoke(() => { GameNameText.Text = GameFullName; GameVersionText.Text = (string)main["tag"]; });
			}
		}

		private static bool SophonFileMatches(string path, SophonAsset asset, CancellationToken ct = default) =>
			SophonFileMatches(path, asset.AssetSize, asset.AssetHash, ct);

		private static bool SophonFileMatches(string path, long size, string hash, CancellationToken ct = default)
		{
			if(!File.Exists(path) || new FileInfo(path).Length != size || string.IsNullOrEmpty(hash)) return false;
			using(var stream = File.OpenRead(path))
			using(var md5 = MD5.Create())
			{
				byte[] buffer = new byte[64 * 1024];
				int read;
				while((read = stream.Read(buffer, 0, buffer.Length)) > 0)
				{
					ct.ThrowIfCancellationRequested();
					md5.TransformBlock(buffer, 0, read, buffer, 0);
				}
				md5.TransformFinalBlock(buffer, 0, 0);
				return string.Equals(BitConverter.ToString(md5.Hash).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase);
			}
		}

		private static string SafeAssetPath(string root, string name)
		{
			if(string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Empty asset path");
			root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
			string path = Path.GetFullPath(Path.Combine(root, name));
			if(!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
				throw new InvalidDataException("Unsafe asset path");
			return path;
		}

		private static async Task FetchAsset(HttpClient client, SophonAsset asset, string destination, CancellationToken ct, Action<long, long> transfer)
		{
			if(SophonFileMatches(destination, asset, ct)) return;
			Directory.CreateDirectory(Path.GetDirectoryName(destination));
			string temp = destination + ".sophon-part";
			if(!SophonFileMatches(temp, asset, ct))
			{
				using(var stream = new FileStream(temp, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
					await asset.WriteToStreamAsync(client, stream, downloadInfoDelegate: (read, written) => transfer(read, written), token: ct);
			}
			if(!SophonFileMatches(temp, asset, ct))
			{
				try { File.Delete(temp); } catch {}
				throw new InvalidDataException("Sophon checksum mismatch: " + asset.AssetName);
			}
			ct.ThrowIfCancellationRequested();
			if(File.Exists(destination))
				File.Replace(temp, destination, null);
			else
				File.Move(temp, destination);
		}

		private async Task RunSophon(string url, string patchUrl, string targetVersion, string sourceVersion, bool preload, long progressFloor, string progressTextKey, CancellationToken ct)
		{
			var root = GameInstallPath;
			var cache = CacheDirectory(targetVersion);
			var patches = Path.Combine(cache, "patches");
			var staging = Path.Combine(cache, "files");
			Directory.CreateDirectory(patches);
			Directory.CreateDirectory(staging);
			var httpHandler = new AbortableHttpClientHandler { MaxConnectionsPerServer = 16 };
			using(var client = new HttpClient(httpHandler))
			{
				client.Timeout = TimeSpan.FromMinutes(10);
				long lastNetworkActivity = DateTime.UtcNow.Ticks;
				void AbortNetwork()
				{
					try { client.CancelPendingRequests(); } catch {}
					httpHandler.AbortActiveStreams();
				}
				using var cancelRegistration = ct.Register(() => ThreadPool.QueueUserWorkItem(_ => AbortNetwork()));
				using var networkWatchdog = new Timer(_ =>
				{
					if(ct.IsCancellationRequested) return;
					long lastActivity = Interlocked.Read(ref lastNetworkActivity);
					if(DateTime.UtcNow.Ticks - lastActivity >= TimeSpan.TicksPerSecond * 35)
					{
						Interlocked.Exchange(ref lastNetworkActivity, DateTime.UtcNow.Ticks);
						AbortNetwork();
					}
				}, null, 35000, 5000);
				var pair = await SophonManifest.CreateSophonChunkManifestInfoPair(client, url, "game", ct);
				if(!pair.IsFound || pair.OtherSophonBuildData == null) throw new InvalidDataException(pair.ReturnMessage);
				var fields = pair.OtherSophonBuildData.ManifestIdentityList;
				var currentNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var cleanup = new List<Tuple<SophonChunkManifestInfoPair, SophonChunkManifestInfoPair>>();
				long total = fields.Sum(x => x.ChunkInfo.UncompressedSize);
				long completed = 0, active = 0, transferred = 0, currentAssetSize = 0;
				var watch = Stopwatch.StartNew();
				long last = -250;
				long lastProgressSave = 0;
				object speedLock = new object();
				long lastSampleTime = watch.ElapsedMilliseconds;
				long lastSampleBytes = 0;
				long currentSpeed = 0;
				double smoothedSpeed = 0;

				Action<bool> report = force =>
				{
					long now = watch.ElapsedMilliseconds;
					if(!force && now - Interlocked.Read(ref last) < 250) return;
					Interlocked.Exchange(ref last, now);
					long done = Interlocked.Read(ref completed) +
						Math.Min(Math.Max(0, Interlocked.Read(ref active)), Math.Max(0, Interlocked.Read(ref currentAssetSize)));
					if(done < progressFloor) done = progressFloor;
					if(done > total) done = total;
					if(done < 0) done = 0;
					if(!preload)
					{
						Interlocked.Exchange(ref sophonProgressBytes, done);
						if(now - Interlocked.Read(ref lastProgressSave) >= 2000)
						{
							Interlocked.Exchange(ref lastProgressSave, now);
							try
							{
								File.WriteAllText(Path.Combine(cache, "progress"), done.ToString());
							}
							catch{}
						}
					}
					long speed = Math.Max(0, Interlocked.Read(ref currentSpeed));
					Dispatcher.BeginInvoke(new Action(() =>
					{
						if(ct.IsCancellationRequested) return;
						double fraction = total > 0 ? Math.Min(1, (double)done / total) : 0;
						string amount = $"{BpUtility.ToBytesCount(done)}/{BpUtility.ToBytesCount(total)}";
						string eta = speed > 0 ? TimeSpan.FromSeconds(Math.Max(0, total - done) / (double)speed).ToString("hh\\:mm\\:ss") : "--";
						string speedText = $"{BpUtility.ToBytesCount(speed)}{App.TextStrings["bytes_per_second"].Substring(1)}";
						TaskbarItemInfo.ProgressValue = fraction;
						if(preload)
						{
							PreloadCircleProgressBar.Value = fraction;
							PreloadBottomText.Text = string.Format(App.TextStrings["label_downloaded_1"], $"{fraction * 100:0.00}");
							PreloadStatusTopRightText.Text = amount;
							PreloadStatusMiddleRightText.Text = eta;
							PreloadStatusBottomRightText.Text = speedText;
						}
						else
						{
							DownloadProgressBar.Value = fraction;
							DownloadProgressText.Text = string.Format(App.TextStrings[progressTextKey], BpUtility.ToBytesCount(done), BpUtility.ToBytesCount(total), $"{fraction * 100:0.00}%");
							DownloadSpeedText.Text = $"{App.TextStrings["label_download_speed"]} {speedText}";
							DownloadETAText.Text = string.Format(App.TextStrings["progresstext_eta"], eta);
						}
					}));
				};
				Action<long> transfer = n =>
				{
					Interlocked.Exchange(ref lastNetworkActivity, DateTime.UtcNow.Ticks);
					Interlocked.Add(ref active, n);
					Interlocked.Add(ref transferred, n);
					report(false);
				};
				Action<long, long> assetTransfer = (progress, network) =>
				{
					Interlocked.Exchange(ref lastNetworkActivity, DateTime.UtcNow.Ticks);
					Interlocked.Add(ref active, progress);
					Interlocked.Add(ref transferred, network);
					report(false);
				};
				using var progressTimer = new Timer(_ =>
				{
					try
					{
						long now = watch.ElapsedMilliseconds;
						long bytes = Math.Max(0, Interlocked.Read(ref transferred));
						lock(speedLock)
						{
							long dt = now - lastSampleTime;
							if(dt >= 100)
							{
								double instant = Math.Max(0, bytes - lastSampleBytes) * 1000.0 / dt;
								smoothedSpeed = smoothedSpeed <= 0 ? instant : (smoothedSpeed * 0.75 + instant * 0.25);
								if(instant <= 0 && smoothedSpeed < 1024)
									smoothedSpeed = 0;
								lastSampleTime = now;
								lastSampleBytes = bytes;
								Interlocked.Exchange(ref currentSpeed, (long)Math.Max(0, smoothedSpeed));
							}
						}
						report(true);
					}
					catch{}
				}, null, 250, 250);

				report(true);
				foreach(var field in fields)
				{
					ct.ThrowIfCancellationRequested();
					var manifest = pair.GetOtherManifestInfoPair(field.MatchingField);
					SophonChunkManifestInfoPair patch = null;
					if(!string.IsNullOrEmpty(sourceVersion) && sourceVersion != targetVersion)
					{
						try
						{
							var candidate = await SophonPatch.CreateSophonChunkManifestInfoPair(client, patchUrl, sourceVersion, field.MatchingField, ct);
							if(candidate.IsFound && candidate.OtherSophonPatchData.TagName == targetVersion) patch = candidate;
						}
						catch(Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
						{
							Log("Sophon delta unavailable; downloading missing assets: " + ex.Message, true, 2);
						}
					}
					if(patch != null) cleanup.Add(Tuple.Create(patch, manifest));
					var delta = new Dictionary<string, SophonPatchAsset>(StringComparer.OrdinalIgnoreCase);
					if(patch != null)
					{
						try
						{
							await foreach(var item in SophonPatch.EnumerateUpdateAsync(client, patch, manifest, sourceVersion, null, ct))
								if(item.PatchMethod == SophonPatchMethod.Patch || item.PatchMethod == SophonPatchMethod.CopyOver)
									delta[item.TargetFilePath] = item;
						}
						catch(Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
						{
							delta.Clear();
							Log("Sophon delta manifest unavailable: " + ex.Message, true, 2);
						}
					}
					await foreach(var asset in SophonManifest.EnumerateAsync(client, manifest, null, ct))
					{
						ct.ThrowIfCancellationRequested();
						if(asset.IsDirectory) continue;
						currentNames.Add(asset.AssetName.Replace('/', '\\'));
						string path = SafeAssetPath(root, asset.AssetName);
						string staged = SafeAssetPath(staging, asset.AssetName);
						Interlocked.Exchange(ref currentAssetSize, asset.AssetSize);
						Interlocked.Exchange(ref active, 0);
						if(!SophonFileMatches(path, asset, ct))
						{
							bool patched = false;
							if(!SophonFileMatches(staged, asset, ct) && delta.TryGetValue(asset.AssetName, out var item))
							{
								try
								{
									SafeAssetPath(root, item.TargetFilePath);
									if(!string.IsNullOrEmpty(item.OriginalFilePath)) SafeAssetPath(root, item.OriginalFilePath);
									// Preloading downloads only patch data. Applying is deferred until release.
									bool sourceValid = item.PatchMethod != SophonPatchMethod.Patch ||
										(!string.IsNullOrEmpty(item.OriginalFilePath) &&
											SophonFileMatches(SafeAssetPath(root, item.OriginalFilePath), item.OriginalFileSize, item.OriginalFileHash, ct));
									if(sourceValid && await item.DownloadPatchAsync(client, root, patches, true, transfer, null, ct))
									{
										if(preload) patched = true;
										else
										{
											await item.ApplyPatchUpdateAsync(client, root, patches, false, transfer, null, null, ct);
											patched = SophonFileMatches(path, asset, ct);
										}
									}
								}
								catch(Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
								{
									Log("Sophon patch fallback: " + ex.Message, true, 2);
								}
							}
							if(!patched)
							{
								await FetchAsset(client, asset, staged, ct, assetTransfer);
								if(!preload)
								{
									Directory.CreateDirectory(Path.GetDirectoryName(path));
									ct.ThrowIfCancellationRequested();
									if(File.Exists(path))
										File.Replace(staged, path, null);
									else
										File.Move(staged, path);
									if(!SophonFileMatches(path, asset, ct)) throw new InvalidDataException("Invalid installed file: " + asset.AssetName);
								}
							}
						}
						Interlocked.Exchange(ref active, 0);
						Interlocked.Exchange(ref currentAssetSize, 0);
						Interlocked.Add(ref completed, asset.AssetSize);
						report(false);
					}
				}
				report(true);
				// Remove only explicitly obsolete, still-unmodified files, after all target manifests succeed.
				if(!preload)
				{
					foreach(var entry in cleanup)
					{
						try
						{
							await foreach(var item in SophonPatch.EnumerateRemovableAsync(client, entry.Item1, entry.Item2, sourceVersion, currentNames, ct))
							{
								ct.ThrowIfCancellationRequested();
								if(currentNames.Contains(item.OriginalFilePath.Replace('/', '\\'))) continue;
								string obsolete = SafeAssetPath(root, item.OriginalFilePath);
								if(SophonFileMatches(obsolete, item.OriginalFileSize, item.OriginalFileHash, ct)) File.Delete(obsolete);
							}
						}
						catch(Exception ex) when (!(ex is OperationCanceledException) && !ct.IsCancellationRequested)
						{
							Log("Sophon obsolete-file cleanup skipped: " + ex.Message, true, 2);
						}
					}
				}
			}
			ct.ThrowIfCancellationRequested();
			if(preload) File.WriteAllText(Path.Combine(cache, "complete"), sourceVersion ?? "");
		}

		private void PrepareDownloadProgressUI(bool resume, string progressTextKey)
		{
			ProgressText.Text = string.Empty;
			ProgressText.Visibility = Visibility.Collapsed;
			ProgressBar.Visibility = Visibility.Collapsed;
			DownloadProgressBarStackPanel.Visibility = Visibility.Visible;
			DownloadETAText.Visibility = Visibility.Visible;
			DownloadSpeedText.Visibility = Visibility.Visible;
			DownloadPauseButton.Visibility = Visibility.Visible;
			DownloadResumeButton.Visibility = Visibility.Collapsed;
			if(!resume)
			{
				DownloadProgressBar.Value = 0;
				DownloadProgressText.Text = string.Format(App.TextStrings[progressTextKey], BpUtility.ToBytesCount(0), BpUtility.ToBytesCount(sophonDecompressedSize), "0.00%");
				DownloadETAText.Text = string.Format(App.TextStrings["progresstext_eta"], "--");
				DownloadSpeedText.Text = $"{App.TextStrings["label_download_speed"]} {App.TextStrings["bytes_per_second"]}";
				Interlocked.Exchange(ref sophonProgressBytes, 0);
				TaskbarItemInfo.ProgressValue = 0;
			}
			else
			{
				TaskbarItemInfo.ProgressValue = DownloadProgressBar.Value;
			}
			TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Normal;
		}

		private void CleanupSophonCache(string version)
		{
			string cache = CacheDirectory(version);
			try
			{
				if(Directory.Exists(cache))
				{
					Directory.Delete(cache, true);
				}
			}
			catch(IOException ex)
			{
				Log("Sophon cache cleanup: " + ex.Message, true, 2);
			}
			catch(UnauthorizedAccessException ex)
			{
				Log("Sophon cache cleanup: " + ex.Message, true, 2);
			}
			string cache_root = Path.Combine(GameInstallPath, ".sophon-cache");
			try
			{
				if(Directory.Exists(cache_root) && !Directory.EnumerateFileSystemEntries(cache_root).Any())
				{
					Directory.Delete(cache_root);
				}
			}
			catch(IOException ex)
			{
				Log("Sophon cache root cleanup: " + ex.Message, true, 2);
			}
			catch(UnauthorizedAccessException ex)
			{
				Log("Sophon cache root cleanup: " + ex.Message, true, 2);
			}
		}

		private async Task DownloadGameFile(bool repair = false)
		{
			if(httptask != null && !httptask.IsCompleted) return;
			if(Process.GetProcessesByName("BH3").Length != 0)
			{
				new DialogWindow(App.TextStrings["msgbox_game_download_error_title"], "Close the game before updating or repairing.").ShowDialog();
				return;
			}
			sophonVerifyMode = repair;
			string progressTextKey = repair ? "progresstext_verified" : "progresstext_downloaded";
			bool isResuming = DownloadPaused;
			bool isInstalled = LocalVersionInfo?.GameInfo?.IsInstalled ?? false;
			string source = LocalVersionInfo?.GameInfo?.Version.ToString();
			string target = HYPGameSophonData["main"]["major"]["version"].ToString();
			string cache = CacheDirectory(target);
			PatchDownload = false;
			Status = repair ? LauncherStatus.Verifying : LauncherStatus.Downloading;
			token = new CancellationTokenSource();
			var ct = token.Token;
			try
			{
				Directory.CreateDirectory(GameInstallPath);
				Directory.CreateDirectory(cache);
				string sourceMarker = Path.Combine(cache, "source-version");
				if(File.Exists(sourceMarker)) source = File.ReadAllText(sourceMarker);
				else File.WriteAllText(sourceMarker, source ?? "");
				long progressFloor = 0;
				string progressMarker = Path.Combine(cache, "progress");
				if(isResuming)
				{
					if(File.Exists(progressMarker) && long.TryParse(File.ReadAllText(progressMarker).Trim(), out long savedProgress))
						progressFloor = Math.Min(Math.Max(0, savedProgress), sophonDecompressedSize);
				}
				else if(File.Exists(progressMarker))
				{
					DeleteFile(progressMarker);
				}
				if(!isResuming && !isInstalled)
				{
					WriteVersionInfo(false, false);
				}
				PrepareDownloadProgressUI(isResuming, progressTextKey);
				LaunchButton.IsEnabled = true;
				LaunchButton.Content = App.TextStrings["button_cancel"];
				httptask = Task.Run(() => RunSophon(sophonBuildUrl, sophonPatchUrl, target, source, false, progressFloor, progressTextKey, ct), ct);
				await httptask;
				ct.ThrowIfCancellationRequested();
				if(!File.Exists(Path.Combine(GameInstallPath, GameExeName))) throw new InvalidDataException("Game executable missing after Sophon download");
				WriteVersionInfo(false, true);
				if(Status == LauncherStatus.Error) return;
				CleanupSophonCache(target);
				Interlocked.Exchange(ref sophonProgressBytes, 0);
				DownloadProgressBarStackPanel.Visibility = Visibility.Collapsed;
				Log("Sophon installation completed");
				Status = LauncherStatus.Ready;
				GameUpdateCheck();
			}
			catch(OperationCanceledException)
			{
				try
				{
					if(Directory.Exists(GameInstallPath))
					{
						Directory.CreateDirectory(cache);
						File.WriteAllText(Path.Combine(cache, "progress"), Interlocked.Read(ref sophonProgressBytes).ToString());
					}
				}
				catch{}
			}
			catch(Exception ex)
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
			if(LegacyBoxActive || !SophonPreloadAvailable || PreloadDownload || (httptask != null && !httptask.IsCompleted)) return;
			var source = HYPGameSophonData["main"]["major"]["version"].ToString();
			var target = sophonPreloadVersion;
			var url = sophonPreloadUrl;
			var patch = sophonPreloadPatchUrl;
			var marker = PreloadMarker();
			if(File.Exists(marker)) File.Delete(marker);
			token = new CancellationTokenSource();
			var ct = token.Token;
			PreloadDownload = true;
			Status = LauncherStatus.Preloading;
			PreloadPauseButton.IsEnabled = true;
			PreloadCircleProgressBar.Value = 0;
			PreloadStatusTopLeftText.Text = App.TextStrings["label_downloaded_2"];
			PreloadStatusMiddleLeftText.Text = App.TextStrings["label_eta"];
			PreloadStatusBottomLeftText.Text = App.TextStrings["label_download_speed"];
			PreloadStatusTopRightText.Text = string.Empty;
			PreloadStatusMiddleRightText.Text = string.Empty;
			PreloadStatusBottomRightText.Text = string.Empty;
			try
			{
				httptask = Task.Run(() => RunSophon(url, patch, target, source, true, 0, "progresstext_downloaded", ct), ct);
				await httptask;
				PreloadDownload = false;
				Status = LauncherStatus.Ready;
				GameUpdateCheck();
			}
			catch(OperationCanceledException)
			{
				PreloadDownload = false;
				PreloadPauseButton.IsEnabled = true;
				PreloadPauseButton.Background = (System.Windows.Media.ImageBrush)Resources["PreloadResumeButton"];
				PreloadBottomText.Text = App.TextStrings["label_paused"];
				TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Paused;
			}
			catch(Exception ex)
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
