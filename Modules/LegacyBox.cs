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
			if(do_not_show_next_time)
			{
				try
				{
					string announcement_id = firstAnnouncement["id"].ToString();
					if(!string.IsNullOrEmpty(announcement_id) && !App.SeenAnnouncements.Contains(announcement_id))
					{
						App.SeenAnnouncements.Add(announcement_id);
						BpUtility.WriteToRegistry("SeenAnnouncements", string.Join(",", App.SeenAnnouncements), RegistryValueKind.String);
					}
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
