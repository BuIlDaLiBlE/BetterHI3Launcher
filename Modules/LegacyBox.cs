using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;
using BetterHI3Launcher.Config;
using BetterHI3Launcher.Utility.Json;
using Microsoft.Win32;

namespace BetterHI3Launcher
{
	public partial class MainWindow
	{
		private void FPSInputBoxTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
		{
			e.Handled = !e.Text.Any(x => char.IsDigit(x));
		}

		// https://stackoverflow.com/q/1268552
		private void FPSInputBoxTextBox_Pasting(object sender, DataObjectPastingEventArgs e)
		{
			bool IsTextAllowed(string text)
			{
				return Array.TrueForAll(text.ToCharArray(), delegate (char c) {return char.IsDigit(c) || char.IsControl(c);});
			}

			if(e.DataObject.GetDataPresent(typeof(string)))
			{
				string text = (string)e.DataObject.GetData(typeof(string));
				if(!IsTextAllowed(text))
				{
					e.CancelCommand();
				}
			}
			else
			{
				e.CancelCommand();
			}
		}

		private void IntroBoxCloseButton_Click(object sender, RoutedEventArgs e)
		{
			LegacyBoxActive = false;
			IntroBox.Visibility = Visibility.Collapsed;
			FetchAnnouncements();
		}

        private async void RepairBoxYesButton_Click(object sender, RoutedEventArgs e)
        {
            // The old repair dialog now uses the same Sophon repair route as the context menu.
            RepairBox.Visibility = Visibility.Collapsed;
            LegacyBoxActive = false;
            await CM_Repair_Click(sender, e);
        }

		private async void RepairBoxGenerateButton_Click(object sender, RoutedEventArgs e)
		{
			async Task Generate()
			{
				string server = null;
				if(Server == HI3Server.GLB)
				{
					server = "global";
				}
				else if(Server == HI3Server.SEA)
				{
					server = "os";
				}
				var dialog = new SaveFileDialog
				{
					InitialDirectory = App.LauncherRootPath,
					Filter = "JSON|*.json",
					FileName = $"bh3_files_{server}_{LocalVersionInfo.GameInfo?.Version.ToString("N")}.json"
				};
				if(dialog.ShowDialog() == true)
				{
					try
					{
						Status = LauncherStatus.Working;
						OptionsButton.Visibility = Visibility.Visible;
						ProgressBar.IsIndeterminate = false;
						TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Normal;
						Log("Generating game file hashes...");
						var files = new DirectoryInfo(GameInstallPath).GetFiles("*", SearchOption.AllDirectories).Where(x =>
						!x.Attributes.HasFlag(FileAttributes.Hidden) &&
						x.Extension != ".bat" &&
						x.Extension != ".dmp" &&
						x.Extension != ".log" &&
						x.Extension != ".zip" &&
						x.Extension != ".7z" &&
						!x.Extension.Contains("_tmp") &&
						x.Name != "ACE-BASE.sys" &&
						x.Name != "blockVerifiedVersion.txt" &&
						x.Name != "config.ini" &&
						x.Name != "manifest.m" &&
						x.Name != "sdk_pkg_version" &&
						x.Name != "UniFairy.sys" &&
						x.Name != "Version.txt" &&
						!x.Name.Contains("AUDIO_Avatar") &&
						!x.Name.Contains("AUDIO_BGM") &&
						!x.Name.Contains("AUDIO_Dialog") &&
						!x.Name.Contains("AUDIO_DLC") &&
						!x.Name.Contains("AUDIO_Event") &&
						!x.Name.Contains("AUDIO_Ex") &&
						!x.Name.Contains("AUDIO_HOT_FIX") &&
						!x.Name.Contains("AUDIO_Main") &&
						!x.Name.Contains("AUDIO_Story") &&
						!x.Name.Contains("AUDIO_Vanilla") &&
						!x.Name.Contains("Blocks_") &&
						!x.Name.Contains("EOSSDK") &&
						!x.DirectoryName.Contains("Cache") &&
						!x.DirectoryName.Contains("Predownload") &&
						!x.DirectoryName.Contains("ScreenShot") &&
						!x.DirectoryName.Contains("ThirdPartyNotice") &&
						!x.DirectoryName.Contains("Video")
						).ToList();

						// Notes for BuIl:
						// By default, DynamicJson.this[] indexer only supports read-only access.
						// To write values into it, you need to use the TrySetValue and TryCreateObject/TryCreateArray
						// methods (see the docs on each method for more details). Here's an example of how to
						// construct a new JSON structure (read-write mode) using DynamicJson.
						// 
						// - neon-nyan ;)

						// -> $ // Creates a new "root" object node
						DynamicJson json = DynamicJson.CreateBlank<JsonObject>();

						// -> $.repair_info // Creates a new "repair_info" object node
						json.TryCreateObject("repair_info", out DynamicJson repair_info);

						// -> $.repair_info.game_version // Sets and add "game_version" property and sets its value
						repair_info.TrySetValue("game_version", HYPGamePackageData["main"]["major"]["version"].ToString());

						// -> $.repair_info.mirrors // Sets and add "mirrors" property and sets its value
						repair_info.TrySetValue("mirrors", string.Empty);

						// -> $.repair_info.zip_urls[] // Creates a new "zip_urls" array node
						repair_info.TryCreateArray("zip_urls", out DynamicJson zip_urls);

						// -> $.repair_info.files // Creates a new "files" object node
						repair_info.TryCreateObject("files", out DynamicJson files_json);

						// -> $.repair_info.files.names[] // Creates a new "names" array node
						files_json.TryCreateArray("names", out DynamicJson names);

						// -> $.repair_info.files.hashes[] // Creates a new "hashes" array node
						files_json.TryCreateArray("hashes", out DynamicJson hashes);

						// -> $.repair_info.files.sizes[] // Creates a new "sizes" array node
						files_json.TryCreateArray("sizes", out DynamicJson sizes);

						// In the end, the above codes will generate a JSON structure like this:
						// {
						//   "repair_info": {
						//     "game_version": "x.x.x",
						//     "mirrors": "",
						//     "zip_urls": [],
						//     "files": {
						//       "names": [],
						//       "hashes": [],
						//       "sizes": []
						//     }
						//   }
						// }

						// Exposes these nodes:
						// - $.repair_info.files.names[]
						// - $.repair_info.files.hashes[]
						// - $.repair_info.files.sizes[]
						JsonArray namesNode = names.Node as JsonArray;
						JsonArray hashesNode = hashes.Node as JsonArray;
						JsonArray sizesNode = sizes.Node as JsonArray;

						int filesCount = files.Count;
						await Task.Run(() =>
						{
							for(int i = 0; i < filesCount; i++)
							{
								string name = files[i].FullName
													  .Replace($"{GameInstallPath}\\", string.Empty)
													  .Replace("\\", "/");

								string hash = BpUtility.CalculateMD5(files[i].FullName);
								long fileSize = files[i].Length;

								namesNode?.Add(name);
								hashesNode?.Add(hash);
								sizesNode?.Add(fileSize);
								Dispatcher.Invoke(() =>
								{
									ProgressText.Text = string.Format(App.TextStrings["progresstext_generating_hash"], i + 1, files.Count);
									var progress = (i + 1f) / files.Count;
									ProgressBar.Value = progress;
									TaskbarItemInfo.ProgressValue = progress;
								});
								Log($"Added: {name}");
							}

							File.WriteAllText(dialog.FileName, json.Node.ToJsonString());
							Log($"Saved JSON: {dialog.FileName}");
						});
						ProgressText.Text = string.Empty;
						ProgressBar.Visibility = Visibility.Collapsed;
						TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
						FlashMainWindow();
						if(new DialogWindow(App.TextStrings["contextmenu_repair"], App.TextStrings["msgbox_repair_7_msg"], DialogWindow.DialogType.Question).ShowDialog() == true)
						{
							ProgressBar.Visibility = Visibility.Visible;
							await Task.Run(() =>
							{
								Log("Zipping, this will take a while...");
								var zip_name = dialog.FileName.Replace(".json", ".zip");
								DeleteFile(zip_name);
								using(var archive = ZipFile.Open(zip_name, ZipArchiveMode.Create))
								{
									for(int i = 0; i < files.Count; i++)
									{
										archive.CreateEntryFromFile(files[i].FullName, files[i].FullName.Replace($"{GameInstallPath}\\", string.Empty));
										Dispatcher.Invoke(() =>
										{
											ProgressText.Text = string.Format(App.TextStrings["progresstext_zipping"], i + 1, files.Count);
											var progress = (i + 1f) / files.Count;
											ProgressBar.Value = progress;
											TaskbarItemInfo.ProgressValue = progress;
										});
									}
								}
								Log("success!", false);
								Log($"Saved ZIP: {zip_name}");
							});
						}
						Status = LauncherStatus.Ready;
					}
					catch(Exception ex)
					{
						Status = LauncherStatus.Error;
						Log($"{ex}", true, 1);
						Status = LauncherStatus.Ready;
					}
				}
			}

			if(new DialogWindow(App.TextStrings["contextmenu_repair"], App.TextStrings["msgbox_repair_6_msg"], DialogWindow.DialogType.Question).ShowDialog() == false)
			{
				return;
			}
			LegacyBoxActive = false;
			RepairBox.Visibility = Visibility.Collapsed;
			await Generate();
		}

		private void RepairBoxCloseButton_Click(object sender, RoutedEventArgs e)
		{
			LegacyBoxActive = false;
			RepairBox.Visibility = Visibility.Collapsed;
		}

		private void FPSInputBoxOKButton_Click(object sender, RoutedEventArgs e)
		{
			try
			{
				FPSLimitInputBoxTextBox.Text = string.Concat(FPSLimitInputBoxTextBox.Text.Where(c => !char.IsWhiteSpace(c)));
				if(string.IsNullOrEmpty(FPSLimitInputBoxTextBox.Text))
				{
					new DialogWindow(App.TextStrings["contextmenu_custom_fps"], App.TextStrings["msgbox_custom_fps_1_msg"]).ShowDialog();
					return;
				}
				int fps_limit = int.Parse(FPSLimitInputBoxTextBox.Text);
				if(fps_limit < 1)
				{
					new DialogWindow(App.TextStrings["contextmenu_custom_fps"], App.TextStrings["msgbox_custom_fps_2_msg"]).ShowDialog();
					return;
				}
				if(fps_limit < 30)
				{
					if(new DialogWindow(App.TextStrings["contextmenu_custom_fps"], App.TextStrings["msgbox_custom_fps_3_msg"], DialogWindow.DialogType.Question).ShowDialog() == false)
					{
						return;
					}
				}
				Log($"Setting FPS limit to {fps_limit}...");
				GameGraphicSettings.TrySetValue("TargetFrameRateForInLevel", fps_limit);
				GameGraphicSettings.TrySetValue("TargetFrameRateForOthers", fps_limit);

				string json = GameGraphicSettings.Node?.ToJsonString();
				var value_after = Encoding.UTF8.GetBytes($"{json}\0");
				var key = Registry.CurrentUser.OpenSubKey(GameRegistryPath, true);
				key.SetValue("GENERAL_DATA_V2_PersonalGraphicsSettingV2_h3480068519", value_after, RegistryValueKind.Binary);
				key.Close();
				FPSInputBox.Visibility = Visibility.Collapsed;
				LegacyBoxActive = false;
				Log("success!", false);
				new DialogWindow(App.TextStrings["contextmenu_custom_fps"], string.Format(App.TextStrings["msgbox_custom_fps_4_msg"], fps_limit)).ShowDialog();
			}
			catch(Exception ex)
			{
				Status = LauncherStatus.Error;
				Log($"{ex}", true, 1);
				new DialogWindow(App.TextStrings["msgbox_generic_error_title"], App.TextStrings["msgbox_generic_error_msg"]).ShowDialog();
				Status = LauncherStatus.Ready;
				return;
			}
		}

		private void FPSInputBoxCancelButton_Click(object sender, RoutedEventArgs e)
		{
			FPSInputBox.Visibility = Visibility.Collapsed;
			LegacyBoxActive = false;
		}

		private void ResolutionInputBoxOKButton_Click(object sender, RoutedEventArgs e)
		{
			try
			{
				ResolutionInputBoxHeightTextBox.Text = string.Concat(ResolutionInputBoxHeightTextBox.Text.Where(c => !char.IsWhiteSpace(c)));
				ResolutionInputBoxWidthTextBox.Text = string.Concat(ResolutionInputBoxWidthTextBox.Text.Where(c => !char.IsWhiteSpace(c)));
				if(string.IsNullOrEmpty(ResolutionInputBoxHeightTextBox.Text) || string.IsNullOrEmpty(ResolutionInputBoxWidthTextBox.Text))
				{
					new DialogWindow(App.TextStrings["contextmenu_custom_resolution"], App.TextStrings["msgbox_custom_fps_1_msg"]).ShowDialog();
					return;
				}
				bool fullscreen = (bool)ResolutionInputBoxFullscreenCheckbox.IsChecked;
				int height = int.Parse(ResolutionInputBoxHeightTextBox.Text);
				int width = int.Parse(ResolutionInputBoxWidthTextBox.Text);
				if(height < 1 || width < 1)
				{
					new DialogWindow(App.TextStrings["contextmenu_custom_resolution"], App.TextStrings["msgbox_custom_fps_2_msg"]).ShowDialog();
					return;
				}
				if(height > width)
				{
					if(new DialogWindow(App.TextStrings["contextmenu_custom_resolution"], App.TextStrings["msgbox_custom_resolution_1_msg"], DialogWindow.DialogType.Question).ShowDialog() == false)
					{
						return;
					}
				}
				string is_fullscreen = fullscreen ? "enabled" : "disabled";
				is_fullscreen = fullscreen ? App.TextStrings["enabled"].ToLower() : App.TextStrings["disabled"].ToLower();
				Log($"Setting game resolution to {width}x{height}, fullscreen {is_fullscreen}...");
				GameScreenSettings.TrySetValue("height", height);
				GameScreenSettings.TrySetValue("width", width);
				GameScreenSettings.TrySetValue("isfullScreen", fullscreen);

				string json = GameScreenSettings.Node?.ToJsonString();
				var value_after = Encoding.UTF8.GetBytes($"{json}\0");
				var key = Registry.CurrentUser.OpenSubKey(GameRegistryPath, true);
				key.SetValue("GENERAL_DATA_V2_ScreenSettingData_h1916288658", value_after, RegistryValueKind.Binary);
				string sm_fullscreen = "Screenmanager Is Fullscreen mode_h3981298716";
				string sm_res_width = "Screenmanager Resolution Width_h182942802";
				string sm_res_height = "Screenmanager Resolution Height_h2627697771";
				if(key.GetValue(sm_fullscreen) != null)
				{
					key.SetValue(sm_fullscreen, fullscreen, RegistryValueKind.DWord);
				}
				if(key.GetValue(sm_res_width) != null)
				{
					key.SetValue(sm_res_width, width, RegistryValueKind.DWord);
				}
				if(key.GetValue(sm_res_height) != null)
				{
					key.SetValue(sm_res_height, height, RegistryValueKind.DWord);
				}
				key.Close();
				ResolutionInputBox.Visibility = Visibility.Collapsed;
				LegacyBoxActive = false;
				Log("success!", false);
				new DialogWindow(App.TextStrings["contextmenu_custom_resolution"], string.Format(App.TextStrings["msgbox_custom_resolution_2_msg"], width, height, is_fullscreen)).ShowDialog();
			}
			catch(Exception ex)
			{
				Status = LauncherStatus.Error;
				Log($"{ex}", true, 1);
				new DialogWindow(App.TextStrings["msgbox_generic_error_title"], App.TextStrings["msgbox_generic_error_msg"]).ShowDialog();
				Status = LauncherStatus.Ready;
				return;
			}
		}

		private void ResolutionInputBoxCancelButton_Click(object sender, RoutedEventArgs e)
		{
			ResolutionInputBox.Visibility = Visibility.Collapsed;
			LegacyBoxActive = false;
		}

		private void ChangelogBoxCloseButton_Click(object sender, RoutedEventArgs e)
		{
			LegacyBoxActive = false;
			ChangelogBox.Visibility = Visibility.Collapsed;
			ChangelogBoxMessageTextBlock.Visibility = Visibility.Collapsed;
		}

		private void AboutBoxGitHubButton_Click(object sender, RoutedEventArgs e)
		{
			LegacyBoxActive = false;
			AboutBox.Visibility = Visibility.Collapsed;
			BpUtility.StartProcess(OnlineVersionInfo["launcher_info"]["links"]["github"], null, App.LauncherRootPath, true);
		}

		private void AboutBoxCloseButton_Click(object sender, RoutedEventArgs e)
		{
			LegacyBoxActive = false;
			AboutBox.Visibility = Visibility.Collapsed;
		}

		private void AnnouncementBoxCloseButton_Click(object sender, RoutedEventArgs e)
		{
			LegacyBoxActive = false;
			AnnouncementBox.Visibility = Visibility.Collapsed;
			bool do_not_show_next_time = (bool)AnnouncementBoxDoNotShowCheckbox.IsChecked;

			DynamicJson firstAnnouncement = App.Announcements.FirstOrDefault();
			if (do_not_show_next_time)
			{
				try
				{
					App.SeenAnnouncements.Add(firstAnnouncement["id"]);
					BpUtility.WriteToRegistry("SeenAnnouncements", string.Join(",", App.SeenAnnouncements), RegistryValueKind.String);
				}
				catch(Exception ex)
				{
					Log($"Failed to write value with key SeenAnnouncements to registry:\n{ex}", true, 1);
				}
			}
			AnnouncementBoxDoNotShowCheckbox.IsChecked = false;
			App.Announcements.Remove(firstAnnouncement);
			if(App.Announcements.Count > 0)
			{
				ShowAnnouncement(App.Announcements.FirstOrDefault());
			}
			else
			{
				LauncherLocalVersionCheck();
			}
		}
	}
}