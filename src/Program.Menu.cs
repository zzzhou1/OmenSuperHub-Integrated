using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hp.Bridge.Client.SDKs.McuSDK2.Common.DataStructure;
using Hp.Bridge.Client.SDKs.PerformanceControl.DataStructure;
using HP.Omen.Core.Common.NVidiaApi;
using HP.Omen.Core.Model.Device.Enums;
using HP.Omen.Core.Model.Device.Models;
using Microsoft.Win32;
using static HP.Omen.Core.Model.Device.Models.GraphicsSwitcherHelper;
using static OmenSuperHub.GpuAppManager;
using static OmenSuperHub.OmenHardware;
using static OmenSuperHub.OmenLighting;

namespace OmenSuperHub {
  static partial class Program {
    static ToolStripMenuItem languageMenu;

    static void InitTrayIcon() {
      trayIcon = new NotifyIcon() {
        Icon = Properties.Resources.smallfan,
        ContextMenuStrip = new ContextMenuStrip(),
        Visible = true
      };
      trayIcon.MouseClick += TrayIcon_MouseClick;

      try {
        // 读取图标配置
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub")) {
          if (key != null) {
            customIcon = (string)key.GetValue("CustomIcon", "original");
            // 检查是否错误配置为自定义图标
            if (customIcon == "custom" && !CheckCustomIcon()) {
              customIcon = "original";
              SaveConfig("CustomIcon");
              trayIcon.Icon = Properties.Resources.smallfan;
              UpdateCheckedState("CustomIcon", Strings.IconOriginal);
            }
          }
        }
      } catch (Exception ex) {
        Logger.Error($"Error restoring configuration: {ex.Message}");
      }

      switch (customIcon) {
        case "original": SetTrayIconOwned(Properties.Resources.smallfan, owned: false); break;
        case "custom": SetCustomIcon(); break;
        case "dynamic": UpdateDynamicIcon(); break;
      }

      BuildTrayMenu(trayIcon.ContextMenuStrip);

      // Initialize tooltip update timer
      tooltipUpdateTimer = new System.Timers.Timer(1000); // Set interval to 1 second (low, default)
      tooltipUpdateTimer.Elapsed += (s, e) => UpdateTooltip();
      tooltipUpdateTimer.AutoReset = true; // Ensure the timer keeps running
      tooltipUpdateTimer.Start();
    }

    static System.ComponentModel.CancelEventHandler trayMenuOpeningHandler;
    static ToolStripDropDownClosingEventHandler trayMenuKeepOpenHandler;
    static CancellationTokenSource trayGpuAppsCts;
    static int trayGpuAppsVer;

    static void BuildTrayMenu(ContextMenuStrip menu) {
      if (trayMenuOpeningHandler != null) { menu.Opening -= trayMenuOpeningHandler; trayMenuOpeningHandler = null; }
      if (trayMenuKeepOpenHandler != null) { menu.Closing -= trayMenuKeepOpenHandler; trayMenuKeepOpenHandler = null; }
      menu.Closing -= TrayMenu_Closing;
      menu.Closing += TrayMenu_Closing;

      var oldItems = new ToolStripItem[menu.Items.Count];
      menu.Items.CopyTo(oldItems, 0);
      menu.Items.Clear();
      foreach (var old in oldItems) {
        try { old.Dispose(); } catch { }
      }

      ToolStripMenuItem sysInfoMenu = new ToolStripMenuItem(Strings.SysInfo);
      sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysModelName}: {deviceDisplayName}") { Enabled = false });
      sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysModelValidation}: {Validation(deviceDisplayName)}") { Enabled = false });
      sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysBoardProduct}: {systemSSID}") { Enabled = false });
      // BIOS 版本
      sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysBiosVersion}: {biosVersion}") { Enabled = false });

      ToolStripMenuItem pawnIOStateMenu = null;
      pawnIOStateMenu = new ToolStripMenuItem($"{Strings.SysPawnIOState}: ") { Enabled = false };
      sysInfoMenu.DropDownItems.Add(pawnIOStateMenu);

      // CPU 完整型号
      string cpuModel = GetCpuModel();
      sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysCpu}: {cpuModel}") { Enabled = false });
      if (maxCPUTemp.HasValue) {
        sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysCpuTjMax}: {maxCPUTemp.Value}°C") { Enabled = false });
      }

      ToolStripMenuItem gpuModelMenu = null, gpuPowerLimitsMenu = null;
      if (hasNVIDIAGpu) {
        gpuModelMenu = new ToolStripMenuItem("GPU: ") { Enabled = false };
        sysInfoMenu.DropDownItems.Add(gpuModelMenu);
        if (maxGPUTemp.HasValue) {
          sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysNvidiaTjMax}: {maxGPUTemp.Value}°C") { Enabled = false });
        }
        gpuPowerLimitsMenu = new ToolStripMenuItem($"{Strings.SysNvidiaPower}: --W / --W") { Enabled = false };
        sysInfoMenu.DropDownItems.Add(gpuPowerLimitsMenu);
        System.Threading.Tasks.Task.Run(() => {
          string gpuModel = GetGpuModelFromNvidiaSmi();
          var limits = GetGpuPowerLimits();
          string limitsText = limits[0] == -2f ? "--W / --W" : $"{limits[0]:F0}W / {limits[1]:F0}W";
          Thread.Sleep(2000);
          uiContext.Post(_ => {
            gpuPowerLimitsMenu.Text = $"{Strings.SysNvidiaPower}: {limitsText}";
            gpuModelMenu.Text = "GPU: " + gpuModel;
          }, null);
        });
      }
      irSensorMenu = new ToolStripMenuItem($"{Strings.SysIRSensor}: --°C") { Enabled = false };
      ambientSensorMenu = new ToolStripMenuItem($"{Strings.SysAmbient}: --°C") { Enabled = false };
      pchSensorMenu = new ToolStripMenuItem($"{Strings.SysPCH}: --°C") { Enabled = false };
      vrSensorMenu = new ToolStripMenuItem($"{Strings.SysVR}: --°C") { Enabled = false };
      sysInfoMenu.DropDownItems.Add(new ToolStripMenuItem($"{Strings.SysKbType}: {GetKeyboardTypeName(kbType)}") { Enabled = false });
      sysInfoMenu.DropDownItems.Add(irSensorMenu);
      sysInfoMenu.DropDownItems.Add(ambientSensorMenu);
      sysInfoMenu.DropDownItems.Add(pchSensorMenu);
      sysInfoMenu.DropDownItems.Add(vrSensorMenu);
      ToolStripMenuItem adapterPowerMenu = null;
      adapterPowerMenu = new ToolStripMenuItem($"{Strings.SysAdapterPower}: ") { Enabled = false };
      sysInfoMenu.DropDownItems.Add(adapterPowerMenu);

      System.Threading.Tasks.Task.Run(() => {
        // PawnIO信息
        if (!IsPawnIOInstalled())
          pawnIOState = Strings.SysPawnIONotInstalled;
        else
          pawnIOState = GetPawnIOState();
        int adapterPower = GetAdapterPower();
        Thread.Sleep(2000);
        uiContext.Post(_ => {
          pawnIOStateMenu.Text = $"{Strings.SysPawnIOState}: {pawnIOState}";
          adapterPowerMenu.Text = $"{Strings.SysAdapterPower}: {adapterPower}W";
        }, null);
      });

      // 订阅 DropDownOpening 和 DropDownClosed 事件来控制是否更新信息
      sysInfoMenu.DropDownOpening += (s, e) => {
        if (hasNVIDIAGpu) {
          System.Threading.Tasks.Task.Run(() => {
            var limits = GetGpuPowerLimits();
            string limitsText = limits[0] == -2f ? "--W / --W" : $"{limits[0]:F0}W / {limits[1]:F0}W";
            // 更新 UI（必须在 UI 线程）
            menu.BeginInvoke(new Action(() => {
              gpuPowerLimitsMenu.Text = $"{Strings.SysNvidiaPower}: {limitsText}";
            }));
          });
        }

        System.Threading.Tasks.Task.Run(() => {
          int irTemp = GetSensorTemperature(0);
          int ambientTemp = GetSensorTemperature(1);
          int pchTemp = GetSensorTemperature(2);
          int vrTemp = GetSensorTemperature(3);
          menu.BeginInvoke(new Action(() => UpdateSensorMenuTexts(irTemp, ambientTemp, pchTemp, vrTemp)));
        });

        isSysInfoMenuOpen = true;
      };
      sysInfoMenu.DropDownClosed += (s, e) => { isSysInfoMenuOpen = false; };

      menu.Items.Add(sysInfoMenu);
      menu.Items.Add(new ToolStripSeparator());

      // ─────────────────────────────────────────────────────────────────────────
      // 预设配置
      // ─────────────────────────────────────────────────────────────────────────
      ToolStripMenuItem presetsMenu = new ToolStripMenuItem(Strings.PresetsMenu);

      presetsMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.PresetNote) { Enabled = false });
      if (isCPUPowerControlSupported) {
        presetsMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.PresetInternalNote) { Enabled = false });
        var builtIns = new (string key, string label, string tip)[] {
          ("PresetExtreme", Strings.PresetExtreme, Strings.PresetExtremeTooltip),
          ("PresetGpuPriority", Strings.PresetGpuPriority, Strings.PresetGpuPriorityTooltip),
          ("PresetLightUse", Strings.PresetLightUse, Strings.PresetLightUseTooltip)
        };
        foreach (var bp in builtIns) {
          string key = bp.key;
          var item = CreateMenuItem(bp.label, "presetsGroup", (s, e) => applyPresetLogic(key), currentPreset == key, bp.tip);
          item.Name = key;
          presetsMenu.DropDownItems.Add(item);
        }
        presetsMenu.DropDownItems.Add(new ToolStripSeparator());
      }

      var customItems = new List<KeyValuePair<string, ToolStripMenuItem>>();
      foreach (string key in CustomPresetKeys) {
        string slot = key;
        var customItem = CreateMenuItem(GetCustomPresetName(slot), "presetsGroup", (s, e) => applyPresetLogic(slot), currentPreset == slot);
        customItem.Name = slot;
        customItems.Add(new KeyValuePair<string, ToolStripMenuItem>(slot, customItem));
      }
      presetsMenu.DropDownOpening += (s, e) => {
        foreach (var pair in customItems) {
          pair.Value.Text = GetCustomPresetName(pair.Key);
        }
      };

      void attachRename(ToolStripMenuItem item, string presetKey) {
        var renameItem = new ToolStripMenuItem(Strings.RenamePreset);
        renameItem.Click += (s, e) => {
          Form renameForm = new Form {
            Width = 400,
            Height = 200,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            Text = Strings.RenamePresetTitle,
            StartPosition = FormStartPosition.CenterScreen
          };
          Label textLabel = new Label() { Left = 10, Top = 10, Width = 360, Text = Strings.RenamePresetPrompt };
          TextBox inputBox = new TextBox() { Left = 10, Top = 40, Width = 360, Text = item.Text };
          Button confirmation = new Button() { Text = "OK", Left = 120, Width = 140, Height = 45, Top = 80, DialogResult = DialogResult.OK };
          renameForm.Controls.Add(textLabel);
          renameForm.Controls.Add(inputBox);
          renameForm.Controls.Add(confirmation);
          renameForm.AcceptButton = confirmation;

          if (renameForm.ShowDialog() == DialogResult.OK) {
            var r = ApplyRenamePresetShared(presetKey, inputBox.Text);
            if (!r.Ok) {
              MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), r.Message ?? Strings.RenamePresetError, Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
          }
        };
        item.DropDownItems.Add(renameItem);
      }

      foreach (var pair in customItems) {
        attachRename(pair.Value, pair.Key);
        presetsMenu.DropDownItems.Add(pair.Value);
      }

      menu.Items.Add(presetsMenu);

      menu.Items.Add(new ToolStripSeparator());

      ToolStripMenuItem fanConfigMenu = new ToolStripMenuItem(Strings.FanConfig);
      fanConfigMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.FanCurveNote) { Enabled = false });
      ToolStripMenuItem AddFanModeItem(string label, string key, string tip, Func<bool> onLeft) {
        var item = new ToolStripMenuItem(label) { Tag = "fanTableGroup", Checked = fanTable.Contains(key), ToolTipText = tip };
        item.MouseUp += (s, e) => {
          if (e.Button == MouseButtons.Left) {
            if (onLeft()) UpdateCheckedState("fanTableGroup", null, item);
          } else if (e.Button == MouseButtons.Right) {
            ShowFanCurveEditor(key + ".txt");
          }
        };
        fanConfigMenu.DropDownItems.Add(item);
        return item;
      }
      AddFanModeItem(Strings.FanSilentMode, "silent", Strings.FanSilentTooltip, () => {
        var r = ApplyFanTableShared("silent");
        if (!r.Ok) StudioDialog.Show(DialogOwner, r.Message ?? Strings.FanCurveLoadFailed, Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return r.Ok;
      });
      AddFanModeItem(Strings.FanCoolMode, "cool", Strings.FanCoolTooltip, () => {
        var r = ApplyFanTableShared("cool");
        if (!r.Ok) StudioDialog.Show(DialogOwner, r.Message ?? Strings.FanCurveLoadFailed, Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return r.Ok;
      });
      AddFanModeItem(Strings.FanCustomMode, "custom", Strings.FanCustomTooltip, () => {
        var r = ApplyFanTableShared("custom");
        if (!r.Ok) StudioDialog.Show(DialogOwner, r.Message ?? Strings.FanCurveLoadFailed, Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return r.Ok;
      });
      AddLibraryMenu(fanConfigMenu);
      fanConfigMenu.DropDownItems.Add(new ToolStripSeparator());
      fanConfigMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.FanResponseSpeed, "tempSensitivityGroup", null, false,
        (Strings.FanRespRealtime, false, () => ApplyFanResponseShared("realtime")),
        (Strings.FanRespHigh, true, () => ApplyFanResponseShared("high")),
        (Strings.FanRespMedium, false, () => ApplyFanResponseShared("medium")),
        (Strings.FanRespLow, false, () => ApplyFanResponseShared("low"))));

      // 高温自动保护开关
      fanConfigMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.FanAutoProtect, "autoFanProtectGroup", Strings.FanAutoProtectNote, false,
        (Strings.FanAutoProtectOn, autoFanProtect == "on", () => ApplyAutoFanProtectShared(true)),
        (Strings.FanAutoProtectOff, autoFanProtect == "off", () => {
          if (autoFanProtect == "off") return;
          if (StudioDialog.Show(DialogOwner,
              "关闭高温自动保护后，手动低转速下 CPU 接近温度上限时将不再自动切回降温曲线。\n\n确定要关闭吗？",
              Strings.FanAutoProtect, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
            UpdateCheckedState("autoFanProtectGroup", Strings.FanAutoProtectOn);
            return;
          }
          ApplyAutoFanProtectShared(false);
        })));

      menu.Items.Add(fanConfigMenu);

      fanControlMenu = new ToolStripMenuItem(Strings.FanControl);
      if (isFanCleanSupported || isFanLegacyCleanSupported) {
        string menuText = isFanCleanSupported ? Strings.CleanCreekMenuItem : Strings.CleanCreekLegacyMenuItem;
        fanControlMenu.DropDownItems.Add(CreateMenuItem(menuText, null, (s, e) => {
          var r = StartFanCleanShared(DialogOwner);
          if (!r.Ok) StudioDialog.Show(DialogOwner, r.Message, Strings.CleanCreekTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }, false));
        fanControlMenu.DropDownItems.Add(new ToolStripSeparator());
      }
      fanControlMenu.DropDownItems.Add(CreateMenuItem(Strings.FanAuto, "fanControlGroup", (s, e) => {
        var r = ApplyFanAutoShared();
        if (!r.Ok) { skipCheckedUpdate = true; MessageBox.Show(DialogOwner, r.Message, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
      }, true));
      fanControlMenu.DropDownItems.Add(CreateMenuItem(Strings.FanMax, "fanControlGroup", (s, e) => {
        var r = ApplyFanMaxShared();
        if (!r.Ok) { skipCheckedUpdate = true; MessageBox.Show(DialogOwner, r.Message, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
      }, false));
      fanControlMenu.DropDownItems.Add(CreateMenuItem(Strings.SetFanSpeedSlider, "fanControlGroup", (s, e) => { }, false));
      int fanMax = platformMaxFanSpeed > 0 ? (int)(platformMaxFanSpeed * 1.1 / 100) : 64;
      bool fanSliderDragging = false;
      bool fanSliderMoved = false;
      (fanTrackBar, fanValueLabel) = AddTrackBarSlider(fanControlMenu, 0, fanMax, fanMax / 2, 800,
        v => $"{v * 100} RPM",
        onValueChanged: v => {
          fanSliderMoved = true;
          ApplyFanManualRpmShared(v * 100, persist: !fanSliderDragging);
        },
        onMouseDown: v => {
          fanSliderDragging = true;
          fanSliderMoved = false;
        },
        onMouseUp: v => {
          bool moved = fanSliderMoved;
          fanSliderDragging = false;
          fanSliderMoved = false;
          if (moved) ApplyFanManualRpmShared(v * 100, persist: true);
        });
      menu.Items.Add(fanControlMenu);

      performanceControlMenu = new ToolStripMenuItem(Strings.PerfControl);
      // 图形模式
      if (supportHotSwitch && (NvGraphicsMode == GraphicsSwitcherMode.Optimus || NvGraphicsMode == GraphicsSwitcherMode.Hybrid)) {
        var hotSwitchItem = CreateMenuItem(Strings.HotSwitch, null, (s, e) => {
          if (NvApiWrapper.NVAPI_SYS_UIControl(true) != 0)
            MessageBox.Show(DialogOwner, Strings.DdsInitFail, Strings.Warning, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }, false);
        hotSwitchItem.CheckOnClick = false;
        performanceControlMenu.DropDownItems.Add(hotSwitchItem);
      }
      ToolStripMenuItem graphicsModeControlMenu = null;
      if (hasNVIDIAGpu) {
        byte supportedGfxModes = GetSupportedGfxModes();
        if (supportedGfxModes != 0) {
          graphicsModeControlMenu = new ToolStripMenuItem(Strings.GraphicsMode);
          graphicsModeControlMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.GfxOnlyInternal) { Enabled = false });
          graphicsModeControlMenu.DropDownItems.Add(new ToolStripSeparator());
          var gfxSpecs = new (byte mask, GraphicsSwitcherMode mode, string name, bool confirmUma)[] {
            (0x08, GraphicsSwitcherMode.Optimus, "NVIDIA Advanced Optimus", false),
            (0x04, GraphicsSwitcherMode.Discrete, "Discrete", false),
            (0x01, GraphicsSwitcherMode.UMAMode, "UMA", true),
            (0x02, GraphicsSwitcherMode.Hybrid, "Hybrid", false)
          };
          foreach (var spec in gfxSpecs) {
            var localSpec = spec;
            if ((supportedGfxModes & localSpec.mask) == 0 && NvGraphicsMode != localSpec.mode) continue;
            graphicsModeControlMenu.DropDownItems.Add(CreateMenuItem(localSpec.name, "graphicsModeGroup", (s, e) => {
              if (localSpec.confirmUma && MessageBox.Show(DialogOwner, Strings.GfxUMAConfirm, Strings.GfxUMATitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
              var res = ApplyGfxModeShared(GfxModeToCode(localSpec.mode));
              MessageBox.Show(DialogOwner, res.Message ?? Strings.GfxUnsupported, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }, NvGraphicsMode == localSpec.mode));
          }
          performanceControlMenu.DropDownItems.Add(graphicsModeControlMenu);
          graphicsModeControlMenu.DropDownOpening += (s, e) => {
            var nvMode = GetGfxMode();
            string chk = nvMode == GraphicsSwitcherMode.Discrete ? "Discrete"
              : nvMode == GraphicsSwitcherMode.Optimus ? "NVIDIA Advanced Optimus"
              : nvMode == GraphicsSwitcherMode.UMAMode ? "UMA" : "Hybrid";
            UpdateCheckedState("graphicsModeGroup", chk);
          };
        }
      }
      if (hasNVIDIAGpu) {
        ToolStripMenuItem gpuAppsMenu = new ToolStripMenuItem(Strings.GpuAppsMenu);
        gpuAppsMenu.DropDownItems.Add(new ToolStripMenuItem("正在查询…") { Enabled = false });
        gpuAppsMenu.DropDownClosed += (s, e) => {
          trayGpuAppsVer++;
          var oldCts = Interlocked.Exchange(ref trayGpuAppsCts, null);
          if (oldCts != null) {
            try { oldCts.Cancel(); } catch { }
            try { oldCts.Dispose(); } catch { }
          }
        };
        gpuAppsMenu.DropDownOpening += async (s, e) => {
          int ver = ++trayGpuAppsVer;
          var prevCts = Interlocked.Exchange(ref trayGpuAppsCts, null);
          if (prevCts != null) {
            try { prevCts.Cancel(); } catch { }
            try { prevCts.Dispose(); } catch { }
          }
          var cts = new CancellationTokenSource();
          trayGpuAppsCts = cts;
          gpuAppsMenu.DropDownItems.Clear();
          gpuAppsMenu.DropDownItems.Add(new ToolStripMenuItem("正在查询独显进程…") { Enabled = false });

          GpuAppsSnapshot snap = null;
          try { snap = await ReadGpuAppsDiagnosticsAsync(cts.Token); }
          catch { }
          if (monitorClosing || ver != trayGpuAppsVer || cts.IsCancellationRequested || gpuAppsMenu.IsDisposed) return;

          gpuAppsMenu.DropDownItems.Clear();
          if (snap == null || !snap.Ok) {
            gpuAppsMenu.DropDownItems.Add(new ToolStripMenuItem(snap?.Error ?? Strings.GpuAppsNone) { Enabled = false });
          } else if (snap.Apps == null || snap.Apps.Length == 0) {
            gpuAppsMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.GpuAppsNone) { Enabled = false });
          } else {
            foreach (var app in snap.Apps) {
              var localApp = app;
              var appItem = new ToolStripMenuItem($"{localApp.Name} (PID: {localApp.Pid})");
              appItem.Click += (sender, args) => {
                if (StudioDialog.Show(DialogOwner, Strings.GpuCloseConfirm(localApp.Name), Strings.GpuCloseTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes) {
                  try { Process.GetProcessById(localApp.Pid).Kill(); }
                  catch (Exception ex) { StudioDialog.Show(DialogOwner, Strings.GpuCloseError(ex.Message), Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error); }
                }
              };
              gpuAppsMenu.DropDownItems.Add(appItem);
            }
          }
        };
        performanceControlMenu.DropDownItems.Add(gpuAppsMenu);

        ToolStripMenuItem restartGpuMenu = new ToolStripMenuItem(Strings.GpuRestartMenu) { ToolTipText = Strings.GpuRestartTooltip };
        restartGpuMenu.Click += (s, e) => {
          if (MessageBox.Show(DialogOwner, Strings.GpuRestartConfirm, Strings.GpuRestartTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            Task.Run(() => RestartGpu());
        };
        performanceControlMenu.DropDownItems.Add(restartGpuMenu);
      }
      performanceControlMenu.DropDownItems.Add(new ToolStripSeparator());
      if (platformSettings != null && platformSettings.UnleashedModeMaxIccMax > 0) {
        ToolStripMenuItem iccMaxMenu = new ToolStripMenuItem(Strings.IccMaxMenu);
        iccMaxMenu.DropDownItems.Add(CreateMenuItem(Strings.NotSet, "iccMaxGroup", (s, e) => {
          iccMax = "null";
          SaveConfig("IccMax");
        }, true));
        for (int ampere = 150; ampere <= 350; ampere += 20) {
          int currentAmpere = ampere;
          iccMaxMenu.DropDownItems.Add(CreateMenuItem(currentAmpere + " A", "iccMaxGroup", (s, e) => {
            iccMax = currentAmpere + " A";
            SetIccMaxByWmi((decimal)currentAmpere);
            SaveConfig("IccMax");
          }, false));
        }
        performanceControlMenu.DropDownItems.Add(iccMaxMenu);
      }
      if (IsLoadLineSupported()) {
        ToolStripMenuItem acLoadLineMenu = new ToolStripMenuItem(Strings.AcLoadLineMenu);
        acLoadLineMenu.DropDownItems.Add(CreateMenuItem(Strings.NotSet, "acLoadLineGroup", (s, e) => {
          acLoadline = "null";
          SaveConfig("AcLoadLine");
        }, true));
        int maxSupportedLevel = GetLoadLineSupportLevels();
        for (int level = 1; level <= maxSupportedLevel; level++) {
          int currentLevel = level;
          string displayText = (180 - 10 * currentLevel).ToString();
          acLoadLineMenu.DropDownItems.Add(CreateMenuItem(displayText, "acLoadLineGroup", (s, e) => {
            acLoadline = currentLevel.ToString();
            SetLoadLine(currentLevel);
            SaveConfig("AcLoadLine");
          }, false));
        }
        performanceControlMenu.DropDownItems.Add(acLoadLineMenu);
      }

      if (isCPUPowerControlSupported) {
        ToolStripMenuItem cpuPowerMenu = new ToolStripMenuItem(Strings.CpuPowerMenu);

        cpuPowerMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.PerfCpuPowerTip) { Enabled = false });
        cpuPowerMenu.DropDownItems.Add(new ToolStripSeparator());
        cpuPowerMenu.DropDownItems.Add(CreateMenuItem(Strings.NotSet, "cpuPowerGroup", (s, e) => ApplyCpuPowerShared(null), true));
        cpuPowerMenu.DropDownItems.Add(CreateMenuItem(Strings.SetCpuPowerSlider, "cpuPowerGroup", (s, e) => { }, false));
        int cpuInit = (platformSettings != null && platformSettings.NbPL1UpperBoundPerformance > 0) ? platformSettings.NbPL1UpperBoundPerformance : 100;
        Action<int> applyCpuPower = v => ApplyCpuPowerShared(v);
        (cpuPowerTrackBar, cpuPowerValueLabel) = AddTrackBarSlider(cpuPowerMenu, 10, 254, cpuInit, 800, v => $"{v} W", applyCpuPower, null, applyCpuPower);
        performanceControlMenu.DropDownItems.Add(cpuPowerMenu);
      }

      ToolStripMenuItem gpuPowerMenu = new ToolStripMenuItem(Strings.GpuPowerControlMenu);
      gpuPowerMenu.DropDownItems.Add(CreateRadioSubMenu("Tgp", "tgpPowerGroup", Strings.PerfTgpTip, true,
        (Strings.Enable, true, () => ApplyGpuPowerShared(true, ppabPower == "on", dState)),
        (Strings.Disable, false, () => ApplyGpuPowerShared(false, ppabPower == "on", dState))));
      gpuPowerMenu.DropDownItems.Add(CreateRadioSubMenu("Ppab", "ppabPowerGroup", Strings.PerfPpabTip, true,
        (Strings.Enable, true, () => ApplyGpuPowerShared(tgpPower == "on", true, dState)),
        (Strings.Disable, false, () => ApplyGpuPowerShared(tgpPower == "on", false, dState))));

      if (platformSettings != null && platformSettings.TppSupport) {
        ToolStripMenuItem tppMenu = new ToolStripMenuItem(Strings.PpabPowerMenu);
        tppMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.PerfTppTip) { Enabled = false });
        tppMenu.DropDownItems.Add(new ToolStripSeparator());
        tppMenu.DropDownItems.Add(CreateMenuItem(Strings.NotSet, "tppPowerGroup", (s, e) => ApplyTppPowerShared(null), true));
        tppMenu.DropDownItems.Add(CreateMenuItem(Strings.SetTppSlider, "tppPowerGroup", (s, e) => { }, false));
        Action<int> applyTpp = v => ApplyTppPowerShared(v);
        (tppTrackBar, tppValueLabel) = AddTrackBarSlider(tppMenu, 20, 254, platformSettings.TppMaxValue, 800, v => $"{v} W", applyTpp, null, applyTpp);
        gpuPowerMenu.DropDownItems.Add(tppMenu);
      }

      gpuPowerMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.DStateSubMenu, "dStateGroup", Strings.PerfDStateTip, true,
        (Strings.Standard, true, () => ApplyGpuPowerShared(tgpPower == "on", ppabPower == "on", "normal")),
        (Strings.LowPower, false, () => ApplyGpuPowerShared(tgpPower == "on", ppabPower == "on", "low"))));

      performanceControlMenu.DropDownItems.Add(gpuPowerMenu);
      if (hasNVIDIAGpu) {
        ToolStripMenuItem gpuCoreOverclockMenu = new ToolStripMenuItem(Strings.GpuCoreOverclock);
        gpuCoreOverclockMenu.DropDownItems.Add(CreateMenuItem(Strings.NotSet, "gpuCoreOverclockGroup", (s, e) => {
          gpuCoreOverclock = -1; Task.Run(() => SetCoreClockOffset(0)); SaveConfig("GpuCoreOverclock");
        }, true));
        gpuCoreOverclockMenu.DropDownItems.Add(CreateMenuItem(Strings.SetGpuCoreOverclockSlider, "gpuCoreOverclockGroup", (s, e) => { }, false));
        Action<int> applyCoreOc = v => {
          gpuCoreOverclock = v * 15;
          Task.Run(() => SetCoreClockOffset(gpuCoreOverclock));
          SaveConfig("GpuCoreOverclock");
          UpdateCheckedState("gpuCoreOverclockGroup", Strings.SetGpuCoreOverclockSlider);
        };
        (gpuCoreOverclockTrackBar, gpuCoreOverclockValueLabel) = AddTrackBarSlider(gpuCoreOverclockMenu, 0, 18,
          gpuCoreOverclock >= 0 ? Math.Max(0, Math.Min(18, gpuCoreOverclock / 15)) : 0, 800, v => $"{v * 15} MHz", applyCoreOc, null, applyCoreOc);
        performanceControlMenu.DropDownItems.Add(gpuCoreOverclockMenu);

        ToolStripMenuItem gpuMemoryOverclockMenu = new ToolStripMenuItem(Strings.GpuMemoryOverclock);
        gpuMemoryOverclockMenu.DropDownItems.Add(CreateMenuItem(Strings.NotSet, "gpuMemoryOverclockGroup", (s, e) => {
          gpuMemoryOverclock = -1; Task.Run(() => SetMemoryClockOffset(0)); SaveConfig("GpuMemoryOverclock");
        }, true));
        gpuMemoryOverclockMenu.DropDownItems.Add(CreateMenuItem(Strings.SetGpuMemoryOverclockSlider, "gpuMemoryOverclockGroup", (s, e) => { }, false));
        Action<int> applyMemOc = v => {
          gpuMemoryOverclock = v * 100;
          Task.Run(() => SetMemoryClockOffset(gpuMemoryOverclock));
          SaveConfig("GpuMemoryOverclock");
          UpdateCheckedState("gpuMemoryOverclockGroup", Strings.SetGpuMemoryOverclockSlider);
        };
        (gpuMemoryOverclockTrackBar, gpuMemoryOverclockValueLabel) = AddTrackBarSlider(gpuMemoryOverclockMenu, 0, 16,
          gpuMemoryOverclock >= 0 ? Math.Max(0, Math.Min(16, gpuMemoryOverclock / 100)) : 0, 800, v => $"{v * 100} MHz", applyMemOc, null, applyMemOc);
        performanceControlMenu.DropDownItems.Add(gpuMemoryOverclockMenu);

        ToolStripMenuItem gpuClockMenu = new ToolStripMenuItem(Strings.GpuClockMenu);
        gpuClockMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.GraphicsBoostClockTip(graphicsBoostClock)) { Enabled = false });
        gpuClockMenu.DropDownItems.Add(CreateMenuItem(Strings.Unlimited, "gpuClockGroup", (s, e) => {
          gpuClock = 0; Task.Run(() => SetGPUClockReset()); SaveConfig("GpuClock");
        }, true));
        gpuClockMenu.DropDownItems.Add(CreateMenuItem(Strings.SetGpuClockSlider, "gpuClockGroup", (s, e) => { }, false));
        int clockMax = (graphicsBoostClock + 300) / 10;
        Action<int> applyGpuClock = v => {
          gpuClock = v * 10;
          Task.Run(() => SetGPUClockLimit(gpuClock));
          SaveConfig("GpuClock");
          UpdateCheckedState("gpuClockGroup", Strings.SetGpuClockSlider);
        };
        (gpuClockTrackBar, gpuClockValueLabel) = AddTrackBarSlider(gpuClockMenu, 21, clockMax, Math.Min(150, clockMax), 800, v => $"{v * 10} MHz", applyGpuClock, applyGpuClock, applyGpuClock);
        performanceControlMenu.DropDownItems.Add(gpuClockMenu);

        InitFrameRateMap();
        ToolStripMenuItem maxFrameRateMenu = new ToolStripMenuItem(Strings.MaxFrameRateMenu);
        maxFrameRateMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.PerfMaxFrameRateTip) { Enabled = false });
        maxFrameRateMenu.DropDownItems.Add(CreateMenuItem(Strings.NotSet, "maxFrameRateGroup", (s, e) => ApplyMaxFrameRateShared(-1), true));
        maxFrameRateMenu.DropDownItems.Add(CreateMenuItem(Strings.SetMaxFrameRateSlider, "maxFrameRateGroup", (s, e) => { }, false));
        int fpsMax = Math.Max(0, frameRateMap.Count - 1);
        Action<int> applyMaxFps = v => ApplyMaxFrameRateShared(IndexToFrameRate(v));
        (maxFrameRateTrackBar, maxFrameRateValueLabel) = AddTrackBarSlider(maxFrameRateMenu, 0, fpsMax, fpsMax, 800,
          v => { int fps = IndexToFrameRate(v); return fps > 0 ? $"{fps} FPS" : Strings.Unlimited; }, applyMaxFps, applyMaxFps, applyMaxFps);
        performanceControlMenu.DropDownItems.Add(maxFrameRateMenu);

        ToolStripMenuItem DBMenu = new ToolStripMenuItem(Strings.DbVersionMenu);
        if (platformSettings != null && platformSettings.TppSupport) {
          DBMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.PerfDbTip) { Enabled = false });
          DBMenu.DropDownItems.Add(new ToolStripSeparator());
        }
        DBMenu.DropDownItems.Add(CreateMenuItem(Strings.DbUnlocked, "DBGroup", (s, e) => { }, false, Strings.PerfDbUnlockTooltip));
        DBMenu.DropDownItems.Add(CreateMenuItem(Strings.DbNormal, "DBGroup", (s, e) => {
          DBVersion = 2;
          Volatile.Write(ref countDB, 0);
          Volatile.Write(ref _dbUnlockActive, 0);
          SyncDbMenuState(true, "");
          //ChangeDBVersion(DBVersion);

          ChangeDBState(true);
          SaveConfig("DBVersion");
          NotifyControlStateChanged();
          TryReplayDeferredPowerAutoSwitch();
        }, true, Strings.PerfDbNormalTooltip));
        performanceControlMenu.DropDownItems.Add(DBMenu);
      }
      menu.Items.Add(performanceControlMenu);

      // ---- 灯光控制 ----
      if (kbType >= 0) {
        byte brightness = GetZoneBrightness();
        var colors = GetZoneStaticColor();
        ToolStripMenuItem lightingControlMenu = new ToolStripMenuItem(Strings.LightingControl);
        if (supportDojo)
          kbControlInterface = LightingControlInterface.Dojo;

        // ---------- 四分区/单分区键盘 ----------
        if (kbType > 0) {
          ToolStripMenuItem kbMenu = new ToolStripMenuItem(Strings.LightingFourZoneKeyboard);
          kbMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.LightingBrightnessRangeTip) { Enabled = false });
          kbMenu.DropDownItems.Add(new ToolStripSeparator());
          AddLightingUI(kbMenu, LightingDevice.Keyboard, true);
          lightingControlMenu.DropDownItems.Add(kbMenu);
        } else {
          lightingControlMenu.DropDownItems.Add(CreateMenuItem(Strings.LightingOn, "lightSwitch", (s1, e1) => {
            SetZoneBrightness(LightingDevice.Keyboard, 228);
          }, brightness == 228));
          lightingControlMenu.DropDownItems.Add(CreateMenuItem(Strings.LightingOff, "lightSwitch", (s1, e1) => {
            SetZoneBrightness(LightingDevice.Keyboard, 100);
          }, brightness == 100));
        }

        // ---------- 灯条 ----------
        if (supportLightbar) {
          ToolStripMenuItem lbMenu = new ToolStripMenuItem(Strings.LightingLightBar);
          lbMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.LightingBrightnessRangeTip) { Enabled = false });
          lbMenu.DropDownItems.Add(new ToolStripSeparator());
          AddLightingUI(lbMenu, LightingDevice.LightBar, false);
          lightingControlMenu.DropDownItems.Add(lbMenu);
        }

        // ---------- 单键 RGB ----------
        if (kbType == NbKeyboardLightingType.RgbPerKey) {
          ToolStripMenuItem perKeyMenu = new ToolStripMenuItem(Strings.LightingPerKeyTitle);
          AddPerKeyLightingUI(perKeyMenu);
          lightingControlMenu.DropDownItems.Add(perKeyMenu);
        }

        // ---------- 状态显示 ----------
        lightingControlMenu.DropDownItems.Add(new ToolStripSeparator());

        var brightnessItem = new ToolStripMenuItem($"{Strings.LightingBrightnessStatus}: {brightness}%") { Enabled = false };
        lightingControlMenu.DropDownItems.Add(brightnessItem);

        ToolStripMenuItem animationItem = null;
        if (supportAni) {
          int currentAnimation = GetCurrentAnimationEffect();
          animationItem = new ToolStripMenuItem($"{Strings.LightingAnimationStatus}: {(currentAnimation != -1 ? "ID " + currentAnimation : Strings.LightingAnimationNone)}") { Enabled = false };
          lightingControlMenu.DropDownItems.Add(animationItem);
        }

        ToolStripMenuItem[] zoneItems = null;
        ToolStripMenuItem singleZoneItem = null;

        if ((kbType == NbKeyboardLightingType.FourZoneWithNumpad || kbType == NbKeyboardLightingType.FourZoneWithoutNumpad) && colors != null && colors.Length == 4) {
          zoneItems = new ToolStripMenuItem[4];
          for (int z = 0; z < 4; z++) {
            zoneItems[z] = new ToolStripMenuItem($"{Strings.LightingZoneTag}{z + 1}: RGB({colors[z].R},{colors[z].G},{colors[z].B})") { Enabled = false };
            lightingControlMenu.DropDownItems.Add(zoneItems[z]);
          }
        } else if ((kbType == NbKeyboardLightingType.OneZoneWithNumpad || kbType == NbKeyboardLightingType.OneZoneWithoutNumpad) && colors != null && colors.Length == 4) {
          singleZoneItem = new ToolStripMenuItem($"{Strings.LightingSingleZoneColor}: RGB({colors[0].R},{colors[0].G},{colors[0].B})") { Enabled = false };
          lightingControlMenu.DropDownItems.Add(singleZoneItem);
        }

        // 每次打开菜单时刷新状态
        lightingControlMenu.DropDownOpening += (s, e) => {
          byte b = GetZoneBrightness();
          var c = GetZoneStaticColor();
          brightnessItem.Text = $"{Strings.LightingBrightnessStatus}: {b}%";
          if (kbType == 0) UpdateCheckedState("lightSwitch", b == 228 ? Strings.LightingOn : Strings.LightingOff);
          if (animationItem != null) {
            int anim = GetCurrentAnimationEffect();
            animationItem.Text = $"{Strings.LightingAnimationStatus}: {(anim != -1 ? "ID " + anim : Strings.LightingAnimationNone)}";
          }
          if (c != null && c.Length == 4) {
            if (zoneItems != null)
              for (int z = 0; z < 4; z++) zoneItems[z].Text = $"{Strings.LightingZoneTag}{z + 1}: RGB({c[z].R},{c[z].G},{c[z].B})";
            if (singleZoneItem != null) singleZoneItem.Text = $"{Strings.LightingSingleZoneColor}: RGB({c[0].R},{c[0].G},{c[0].B})";
          }
        };

        menu.Items.Add(lightingControlMenu);
      }

      menu.Items.Add(new ToolStripSeparator());
      ToolStripMenuItem CreateMonitorMetricItem(MonitorMetricSpec spec) {
        var item = new ToolStripMenuItem(spec.Label()) { Tag = spec.Group, Checked = spec.Get() };
        item.Click += (s, e) => {
          bool value = !spec.Get();
          ApplyMonitorMetricShared(spec.Key, value);
        };
        return item;
      }

      ToolStripMenuItem hardwareMonitorMenu = new ToolStripMenuItem(Strings.HwMonitor);
      ToolStripMenuItem monitorCPUMenu = new ToolStripMenuItem(Strings.MonitorCpuLabel);
      monitorCPUMenu.DropDownItems.Add(CreateMenuItem(Strings.MonitorCpuOn, "monitorCPUGroup", (s, e) => ToggleHardwareMonitor(true, true), true));
      monitorCPUMenu.DropDownItems.Add(CreateMenuItem(Strings.MonitorCpuOff, "monitorCPUGroup", (s, e) => ToggleHardwareMonitor(true, false), false));
      monitorCPUMenu.DropDownItems.Add(new ToolStripSeparator());
      for (int i = 0; i < 3; i++) monitorCPUMenu.DropDownItems.Add(CreateMonitorMetricItem(MonitorMetrics[i]));
      hardwareMonitorMenu.DropDownItems.Add(monitorCPUMenu);

      if (hasNVIDIAGpu) {
        ToolStripMenuItem monitorGPUMenu = new ToolStripMenuItem(Strings.MonitorGpuLabel);
        monitorGPUMenu.DropDownItems.Add(CreateMenuItem(Strings.MonitorGpuOn, "monitorGPUGroup", (s, e) => ToggleHardwareMonitor(false, true), true));
        monitorGPUMenu.DropDownItems.Add(CreateMenuItem(Strings.MonitorGpuOff, "monitorGPUGroup", (s, e) => ToggleHardwareMonitor(false, false), false));
        monitorGPUMenu.DropDownItems.Add(new ToolStripSeparator());
        for (int i = 3; i < 6; i++) monitorGPUMenu.DropDownItems.Add(CreateMonitorMetricItem(MonitorMetrics[i]));
        hardwareMonitorMenu.DropDownItems.Add(monitorGPUMenu);
      }

      hardwareMonitorMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.MonitorFanLabel, "monitorFanGroup", null, false,
        (Strings.MonitorFanOn, false, () => ApplyMonitorFanShared(true)),
        (Strings.MonitorFanOff, true, () => ApplyMonitorFanShared(false))));
      hardwareMonitorMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.MonitorRefresh, "monitorRefreshGroup", null, false,
        (Strings.MonitorRefreshHigh, false, () => ApplyRefreshRateShared(true)),
        (Strings.MonitorRefreshLow, true, () => ApplyRefreshRateShared(false))));
      hardwareMonitorMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.TempDisplay, "tempDisplayGroup", null, false,
        (Strings.TempSmoothed, true, () => ApplyTempDisplayShared(false)),
        (Strings.TempRaw, false, () => ApplyTempDisplayShared(true))));
      hardwareMonitorMenu.DropDownItems.Add(new ToolStripSeparator());
      var pauseOutput = new ToolStripMenuItem("暂停历史和壁纸更新") {
        CheckOnClick = true, Checked = publishingPaused,
        ToolTipText = "仅本次运行有效。悬浮窗、风扇控制和预设继续工作。"
      };
      pauseOutput.CheckedChanged += (sender, args) => { if (!IsTrayUiSyncing) ApplyPublishingPausedShared(pauseOutput.Checked); };
      hardwareMonitorMenu.DropDownItems.Add(pauseOutput);
      menu.Items.Add(hardwareMonitorMenu);

      ToolStripMenuItem floatingBarMenu = CreateRadioSubMenu(Strings.FloatingBar, "floatingBarGroup", Strings.FloatingToggleTip, false,
        (Strings.FloatingHide, true, () => ApplyOverlayVisibleShared(false)),
        (Strings.FloatingShow, false, () => ApplyOverlayVisibleShared(true)));
      floatingBarMenu.DropDownItems.Add(new ToolStripSeparator());
      floatingBarMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.SetTextSizeSlider) { Enabled = false });
      (textSizeTrackBar, textSizeLabel) = AddTrackBarSlider(floatingBarMenu, 6, 18, 10, 400,
        v => $"{v * 4}",
        onValueChanged: v => { textSize = v * 4; QueueRedraw(); SaveConfig("FloatingBarSize"); NotifyControlStateChanged(); },
        onMouseDown: null,
        onMouseUp: v => { SaveConfig("FloatingBarSize"); NotifyControlStateChanged(); });
      floatingBarMenu.DropDownItems.Add(new ToolStripSeparator());
      AddPlacementMenu(floatingBarMenu);
      floatingBarMenu.DropDownItems.Add(new ToolStripSeparator());

      // ---- 显示器选择 ----
      ToolStripMenuItem floatingScreenMenu = new ToolStripMenuItem(Strings.FloatingScreen);
      // 每次打开时动态枚举当前所有显示器，并标记当前选中项
      floatingScreenMenu.DropDownOpening += (s, e) => {
        floatingScreenMenu.DropDownItems.Clear();
        var screens = Screen.AllScreens
            .OrderBy(sc => sc.Primary ? 0 : 1)
            .ThenBy(sc => sc.Bounds.Left)
            .ToArray();
        for (int idx = 0; idx < screens.Length; idx++) {
          var sc = screens[idx];
          int displayNum = idx + 1;
          string deviceName = sc.DeviceName;
          string label = $"{Strings.FloatingScreen} {displayNum}";
          if (sc.Primary) label += $"  ({Strings.FloatingScreenPrimary})";
          bool isCurrent = floatingBarScreen == deviceName
                        || (string.IsNullOrEmpty(floatingBarScreen) && sc.Primary);
          var screenItem = new ToolStripMenuItem(label) {
            Tag = "floatingScreenGroup",
            Checked = isCurrent
          };
          screenItem.Click += (sender, args) => {
            foreach (ToolStripMenuItem mi in floatingScreenMenu.DropDownItems.OfType<ToolStripMenuItem>())
              mi.Checked = (mi == screenItem);
            ApplyOverlayScreenShared(deviceName);
          };
          floatingScreenMenu.DropDownItems.Add(screenItem);
        }
      };
      floatingBarMenu.DropDownItems.Add(floatingScreenMenu);
      menu.Items.Add(floatingBarMenu);
      menu.Items.Add("OSH 控制中心…",null,(s,e)=>OpenControlCenter());
      var historyItem = new ToolStripMenuItem("硬件历史与预设对比");
      historyItem.Click += (sender, args) => ShowMonitorHistory();
      Action syncHistoryItem = () => {
        string error = storage?.LastError;
        historyItem.Text = string.IsNullOrEmpty(error) ? "硬件历史与预设对比" : "硬件历史（写入异常）";
        historyItem.ToolTipText = error ?? "最近七天 · 温度、功耗、风扇和频率";
        if (pauseOutput.Checked != publishingPaused) {
          using (BeginTrayUiSync()) pauseOutput.Checked = publishingPaused;
        }
      };
      historyItem.MouseEnter += (sender, args) => syncHistoryItem();
      trayMenuOpeningHandler = (sender, args) => syncHistoryItem();
      menu.Opening += trayMenuOpeningHandler;
      menu.Items.Add(historyItem);
      menu.Items.Add(PhaseMenu());
      ToolStripMenuItem omenKeyMenu = new ToolStripMenuItem(Strings.OmenKeyMenu);
      omenKeyMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeyDefault, "omenKeyGroup", (s, e) => {
        ApplyOmenKeyActionShared(OmenKeyActions.Default);
      }, omenKey == OmenKeyActions.Default));
      omenKeyMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeyToggle, "omenKeyGroup", (s, e) => {
        ApplyOmenKeyActionShared(OmenKeyActions.Overlay);
      }, omenKey == OmenKeyActions.Overlay));

      bool keepOmenKeyPresetCandidatesMenuOpen = false;

      ToolStripMenuItem omenKeyPresetCandidatesMenu = CreateMenuItem(Strings.OmenKeySwitchPreset, "omenKeyGroup", (s, e) => {
        ApplyOmenKeyActionShared(OmenKeyActions.Preset);
      }, omenKey == OmenKeyActions.Preset);

      omenKeyPresetCandidatesMenu.DropDownItems.Add(new ToolStripMenuItem());
      trayMenuKeepOpenHandler = (s, e) => {
        if (keepOmenKeyPresetCandidatesMenuOpen && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) {
          e.Cancel = true;
        }
      };
      menu.Closing += trayMenuKeepOpenHandler;
      omenKeyMenu.DropDown.Closing += trayMenuKeepOpenHandler;
      omenKeyPresetCandidatesMenu.DropDown.Closing += trayMenuKeepOpenHandler;
      omenKeyPresetCandidatesMenu.DropDown.Closed += (s, e) => {
        keepOmenKeyPresetCandidatesMenuOpen = false;
      };
      omenKeyPresetCandidatesMenu.DropDown.MouseLeave += (s, e) => {
        var dropDown = omenKeyPresetCandidatesMenu.DropDown;
        if (!dropDown.ClientRectangle.Contains(dropDown.PointToClient(Control.MousePosition))) {
          dropDown.Close(ToolStripDropDownCloseReason.CloseCalled);
        }
      };
      omenKeyPresetCandidatesMenu.DropDownOpening += (s, e) => {
        omenKeyPresetCandidatesMenu.DropDownItems.Clear();

        omenKeyPresetCandidatesMenu.DropDownItems.Add(
            new ToolStripMenuItem(Strings.scrollHint) { Enabled = false });
        omenKeyPresetCandidatesMenu.DropDownItems.Add(new ToolStripSeparator());

        var selectedPresetKeys = GetOmenKeyPresetCandidateKeys();
        foreach (string presetKey in GetAvailablePresetKeys()) {
          string localPresetKey = presetKey;
          var presetItem = new ToolStripMenuItem(GetPresetDisplayName(localPresetKey)) {
            Checked = selectedPresetKeys.Contains(localPresetKey),
            CheckOnClick = false
          };
          presetItem.MouseDown += (sender, args) => {
            if (args.Button == MouseButtons.Left) {
              keepOmenKeyPresetCandidatesMenuOpen = true;
            }
          };
          presetItem.Click += (sender, args) => {
            keepOmenKeyPresetCandidatesMenuOpen = true;
            bool nextState = !presetItem.Checked;
            if (ApplyOmenKeyCandidateShared(localPresetKey, nextState).Ok) {
              presetItem.Checked = nextState;
            } else {
              presetItem.Checked = true;
            }
            menu.BeginInvoke(new Action(() => keepOmenKeyPresetCandidatesMenuOpen = false));
          };
          omenKeyPresetCandidatesMenu.DropDownItems.Add(presetItem);
        }
      };
      omenKeyMenu.DropDownItems.Add(omenKeyPresetCandidatesMenu);

      ToolStripMenuItem omenKeyLaunchAppMenu = CreateMenuItem(Strings.OmenKeyLaunchApp, "omenKeyGroup", (s, e) => {
        if (!IsOmenKeyAppTargetAvailable()) {
          skipCheckedUpdate = true;
          SelectOmenKeyApp();
        } else {
          ApplyOmenKeyActionShared(OmenKeyActions.App);
        }
      }, omenKey == OmenKeyActions.App);

      var currentAppItem = new ToolStripMenuItem($"{Strings.OmenKeyCurrentApp}: {GetOmenKeyAppDisplayName()}") { Enabled = false };

      // Refresh display items every time the submenu opens.
      // This covers: (a) initial startup where BuildTrayMenu runs before RestoreConfig loads saved values,
      // and (b) any stale state after actions that don't trigger a full menu rebuild.
      omenKeyLaunchAppMenu.DropDownOpening += (s, e) => {
        currentAppItem.Text = $"{Strings.OmenKeyCurrentApp}: {GetOmenKeyAppDisplayName()}";
      };

      omenKeyLaunchAppMenu.DropDownItems.Add(currentAppItem);
      omenKeyLaunchAppMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeySelectDesktopApp, null, (s, e) => {
        // Modeless editor: bring the existing window to the front when it is already open.
        SelectOmenKeyApp();
      }, false));
      omenKeyLaunchAppMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeySelectUwpApp, null, (s, e) => {
        SelectOmenKeyUwpApp();
      }, false));
      omenKeyLaunchAppMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeyClearApp, null, (s, e) => {
        ApplyClearOmenKeyAppShared();
        currentAppItem.Text = $"{Strings.OmenKeyCurrentApp}: {GetOmenKeyAppDisplayName()}";
      }, false));
      omenKeyMenu.DropDownItems.Add(omenKeyLaunchAppMenu);

      ToolStripMenuItem omenKeyShortcutMenu = CreateMenuItem(Strings.OmenKeyShortcut, "omenKeyGroup", (s, e) => {
        if (string.IsNullOrWhiteSpace(omenKeyShortcut)) {
          skipCheckedUpdate = true;
          SelectOmenKeyShortcut();
        } else {
          ApplyOmenKeyActionShared(OmenKeyActions.Shortcut);
        }
      }, omenKey == OmenKeyActions.Shortcut);

      var currentShortcutItem = new ToolStripMenuItem($"{Strings.OmenKeyCurrentShortcut}: {FormatOmenKeyShortcut(omenKeyShortcut)}") { Enabled = false };

      omenKeyShortcutMenu.DropDownOpening += (s, e) => {
        currentShortcutItem.Text = $"{Strings.OmenKeyCurrentShortcut}: {FormatOmenKeyShortcut(omenKeyShortcut)}";
      };

      omenKeyShortcutMenu.DropDownItems.Add(currentShortcutItem);
      omenKeyShortcutMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeySetShortcut, null, (s, e) => {
        SelectOmenKeyShortcut();
      }, false));
      omenKeyShortcutMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeyClearShortcut, null, (s, e) => {
        ApplyClearOmenKeyShortcutShared();
        currentShortcutItem.Text = $"{Strings.OmenKeyCurrentShortcut}: {FormatOmenKeyShortcut(omenKeyShortcut)}";
      }, false));
      omenKeyMenu.DropDownItems.Add(omenKeyShortcutMenu);

      omenKeyMenu.DropDownItems.Add(new ToolStripSeparator());
      omenKeyMenu.DropDownItems.Add(CreateMenuItem(Strings.OmenKeyNone, "omenKeyGroup", (s, e) => {
        ApplyOmenKeyActionShared(OmenKeyActions.None);
      }, omenKey == OmenKeyActions.None));

      menu.Items.Add(omenKeyMenu);

      ToolStripMenuItem settingMenu = new ToolStripMenuItem(Strings.OtherSettings);
      languageMenu = new ToolStripMenuItem(Strings.LanguageMenu);
      var langItems = new (string label, string code)[] {
        (Strings.LangSimplified,  "zh-CN"),
        (Strings.LangTraditional, "zh-TW"),
        (Strings.LangEnglish,     "en"),
      };
      foreach (var lang in langItems) {
        var localLang = lang;
        var langItem = new ToolStripMenuItem(localLang.label) {
          Tag = "languageGroup",
          Checked = (appLanguage == localLang.code)
        };
        langItem.Click += (s, e) => {
          if (appLanguage == localLang.code) return;

          foreach (var hf in Application.OpenForms.OfType<HelpForm>().ToList()) {
            try { if (!hf.IsDisposed) hf.Close(); } catch { }
          }
          appLanguage = localLang.code;
          ApplyLanguage(appLanguage);
          SaveConfig("AppLanguage");
          RefreshMenu();
          UpdateTrayIconText();
          NotifyControlStateChanged();
        };
        languageMenu.DropDownItems.Add(langItem);
      }
      settingMenu.DropDownItems.Add(languageMenu);
      settingMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.IconMenu, "customIconGroup", null, false,
        (Strings.IconOriginal, true, () => ApplyCustomIconShared("original")),
        (Strings.IconCustom, false, () => ApplyCustomIconShared("custom")),
        (Strings.IconDynamic, false, () => ApplyCustomIconShared("dynamic"))));
      settingMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.DataLocalize, "dataLocalizeGroup", null, false,
        (Strings.Enable, false, () => { dataLocalize = "on"; SaveConfig("DataLocalize"); }),
        (Strings.Disable, true, () => { dataLocalize = "off"; SaveConfig("DataLocalize"); })));
      settingMenu.DropDownItems.Add(CreateRadioSubMenu(Strings.AutoStart, "autoStartGroup", null, false,
        (Strings.Enable, false, () => ApplyAutoStartShared(true)),
        (Strings.Disable, true, () => ApplyAutoStartShared(false))));

      menu.Items.Add(settingMenu);

      menu.Items.Add(new ToolStripSeparator()); // Separator between groups
      menu.Items.Add(CreateMenuItem(Strings.Help, null, (s, e) => {
        HelpForm.Instance.Show();
      }, false));
      menu.Items.Add(new ToolStripSeparator()); // Separator between groups
      menu.Items.Add(CreateMenuItem(Strings.Exit, null, (s, e) => Exit(), false));

      // 所有菜单项添加完毕后，递归挂载 Closing 事件
      AttachClosingHandler(menu);
    }

    static void AttachClosingHandler(ToolStripDropDown dropDown) {
      dropDown.Closing -= TrayMenu_Closing;
      dropDown.Closing += TrayMenu_Closing;

      foreach (ToolStripItem item in dropDown.Items) {
        if (item is ToolStripMenuItem menuItem && menuItem.HasDropDownItems) {
          AttachClosingHandler(menuItem.DropDown);
        }
      }
    }

    static void TrayMenu_Closing(object sender, ToolStripDropDownClosingEventArgs e) {
      if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) {
        e.Cancel = true;  // 只拦截点击菜单项导致的关闭
      }
      // 其余原因（失焦、ESC、AppClicked 等）全部放行，不设 e.Cancel
    }

    static ToolStripMenuItem FindMenuItemByName(ToolStripItemCollection items, string name) {
      foreach (ToolStripMenuItem item in items.OfType<ToolStripMenuItem>()) {
        if (item.Name == name) return item;
        if (item.HasDropDownItems) {
          var found = FindMenuItemByName(item.DropDownItems, name);
          if (found != null) return found;
        }
      }
      return null;
    }

    public static void StartCleanCreekWithProgress(int durationMs, string title, Action startCleanAction, Action stopCleanAction, IWin32Window owner = null) {
      float scale = StudioUi.Dpi();
      int Px(int v) => (int)Math.Round(v * scale);
      using (var progressForm = new Form {
        Text = title,
        ClientSize = new System.Drawing.Size(Px(340), Px(136)),
        FormBorderStyle = FormBorderStyle.FixedDialog,
        ControlBox = false,
        StartPosition = owner != null ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen,
        BackColor = StudioUi.Page,
        ForeColor = StudioUi.Ink,
        Icon = Properties.Resources.fan
      })
      using (var timer = new System.Windows.Forms.Timer { Interval = 1000 }) {
        StudioUi.CaptionTheme(progressForm);
        activeCleanCreekForm = progressForm;

        var lblMessage = new Label {
          Text = string.Format(Strings.CleanCreekProgressMessageTemplate, Math.Max(1, durationMs / 1000)),
          ForeColor = StudioUi.Ink,
          BackColor = StudioUi.Page,
          Font = new System.Drawing.Font("Microsoft YaHei UI", 10f),
          Location = new System.Drawing.Point(Px(20), Px(22)),
          Size = new System.Drawing.Size(Px(300), Px(44)),
          TextAlign = ContentAlignment.MiddleCenter
        };

        var btnStop = new StudioButton(scale, Strings.CleanCreekStopButton, null, () => {
          timer.Stop();
          progressForm.Close();
        }) { BackColor = StudioUi.Page, Primary = true };
        btnStop.SetBounds(Px(110), Px(82), Px(120), Px(34));

        progressForm.Controls.Add(lblMessage);
        progressForm.Controls.Add(btnStop);

        DateTime startTime = DateTime.Now;
        timer.Tick += (sender, e) => {
          TimeSpan elapsed = DateTime.Now - startTime;
          int remaining = (int)Math.Ceiling((durationMs - elapsed.TotalMilliseconds) / 1000.0);
          if (remaining <= 0) {
            timer.Stop();
            if (!progressForm.IsDisposed) progressForm.Close();
          } else {
            lblMessage.Text = string.Format(Strings.CleanCreekProgressMessageTemplate, remaining);
          }
        };

        progressForm.FormClosed += (sender, e) => {
          timer.Stop();
          if (ReferenceEquals(activeCleanCreekForm, progressForm)) activeCleanCreekForm = null;
          stopCleanAction?.Invoke();
        };

        startCleanAction?.Invoke();
        timer.Start();

        if (owner != null) progressForm.ShowDialog(owner);
        else progressForm.ShowDialog();
      }
    }

    public class CustomTrackBar : TrackBar {
      private const int WM_MOUSEWHEEL = 0x020A;

      protected override void WndProc(ref Message m) {
        if (m.Msg == WM_MOUSEWHEEL) {
          // 解析滚轮滚动量
          int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
          Console.WriteLine($"delta: {delta}");
          if (delta < 120 || delta > 120) {
            delta = delta > 0 ? 120 : -120;
          }
          int newValue = this.Value + delta / 120;
          if (newValue < this.Minimum) newValue = this.Minimum;
          if (newValue > this.Maximum) newValue = this.Maximum;
          if (newValue != this.Value)
            this.Value = newValue;        // 触发 ValueChanged 事件

          // 标记消息已处理，不再调用默认窗口过程
          m.Result = IntPtr.Zero;
          return;
        }
        base.WndProc(ref m);
      }
    }

    public class ToolStripTrackBar : ToolStripControlHost {
      public ToolStripTrackBar() : base(new CustomTrackBar()) {
        // 确保宿主允许自定义宽度，内部控件填充
        this.AutoSize = false;
        this.Width = 800;          // 默认宽度
        TrackBarControl.Dock = DockStyle.Fill;
      }

      // 公开内部 TrackBar 控件
      public TrackBar TrackBarControl => Control as TrackBar;

      // 常用属性代理
      public int Minimum {
        get => TrackBarControl.Minimum;
        set => TrackBarControl.Minimum = value;
      }

      public int Maximum {
        get => TrackBarControl.Maximum;
        set => TrackBarControl.Maximum = value;
      }

      public int Value {
        get => TrackBarControl.Value;
        set => TrackBarControl.Value = value;
      }

      public int TickFrequency {
        get => TrackBarControl.TickFrequency;
        set => TrackBarControl.TickFrequency = value;
      }

      // 事件代理
      public event EventHandler ValueChanged {
        add => TrackBarControl.ValueChanged += value;
        remove => TrackBarControl.ValueChanged -= value;
      }

      // 注意：使用 new 隐藏基类 MouseUp，并使用 MouseEventHandler
      public new event MouseEventHandler MouseUp {
        add => TrackBarControl.MouseUp += value;
        remove => TrackBarControl.MouseUp -= value;
      }

      public new event MouseEventHandler MouseDown {
        add => TrackBarControl.MouseDown += value;
        remove => TrackBarControl.MouseDown -= value;
      }
    }

    static ToolStripMenuItem CreateRadioSubMenu(string title, string group, string tip, bool tipSeparator,
        params (string label, bool isChecked, Action onClick)[] options) {
      var sub = new ToolStripMenuItem(title);
      if (!string.IsNullOrEmpty(tip)) {
        sub.DropDownItems.Add(new ToolStripMenuItem(tip) { Enabled = false });
        if (tipSeparator) sub.DropDownItems.Add(new ToolStripSeparator());
      }
      foreach (var opt in options) {
        var local = opt;
        sub.DropDownItems.Add(CreateMenuItem(local.label, group, (s, e) => local.onClick(), local.isChecked));
      }
      return sub;
    }

    static (ToolStripTrackBar bar, ToolStripMenuItem label) AddTrackBarSlider(
        ToolStripMenuItem parent, int min, int max, int initial, int width,
        Func<int, string> formatValue, Action<int> onValueChanged,
        Action<int> onMouseDown, Action<int> onMouseUp) {
      var bar = new ToolStripTrackBar {
        Minimum = min, Maximum = max, Value = initial,
        TickFrequency = max - min, Width = width
      };
      var label = new ToolStripMenuItem(string.Format(Strings.CurrentSliderValueTemp, formatValue(bar.Value))) { Enabled = false };
      if (onMouseDown != null) bar.MouseDown += (s, e) => { if (!IsTrayUiSyncing) onMouseDown(bar.Value); };
      bar.ValueChanged += (s, e) => {
        int val = bar.Value;
        label.Text = string.Format(Strings.CurrentSliderValueTemp, formatValue(val));
        if (!IsTrayUiSyncing) onValueChanged(val);
      };
      if (onMouseUp != null) bar.MouseUp += (s, e) => { if (!IsTrayUiSyncing) onMouseUp(bar.Value); };
      parent.DropDownItems.Add(bar);
      parent.DropDownItems.Add(label);
      return (bar, label);
    }

    static void ToggleHardwareMonitor(bool isCpu, bool enable) {
      if (enable) {
        bool wasAllOff = !monitorCPU && !monitorGPU;
        long nowEnable = monitorClock.ElapsedMilliseconds;
        lock (powerGate) {
          Volatile.Write(ref sensorSilenceSinceMs, nowEnable);
          sensorStallRestarts = 0;
          if (isCpu) {
            monitorCPU = true; cpuTempReady = false; lastCpuTempMs = 0; cpuMonitorEnabledAtMs = nowEnable;
            rawPowerCPU = rawFrequencyCPU = CPUPower = CPUFrequency = 0f;
          } else {
            monitorGPU = true; gpuTempReady = false; lastGpuTempMs = 0; gpuMonitorEnabledAtMs = nowEnable;
            rawPowerGPU = rawFrequencyGPU = GPUPower = GPUFrequency = 0f;
          }
        }
        if (wasAllOff) {
          Volatile.Write(ref sensorSilenceSinceMs, nowEnable);
          tempReady = false;
          if (isCpu) {
            gpuTempReady = false;
          } else {
            cpuTempReady = false;
            rawPowerCPU = rawFrequencyCPU = CPUPower = CPUFrequency = 0f;
          }
          StartHardwareMonitor();
        } else {
          if (isCpu) SetCpuMonitorState(true);
          else SetGpuMonitorState(true);
        }
      } else {
        bool otherOn = isCpu ? monitorGPU : monitorCPU;
        if (!otherOn && fanControl == "auto") {
          MessageBox.Show(DialogOwner, Strings.MonitorAutoFanWarning, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
          if (isCpu) UpdateCheckedState("monitorCPUGroup", monitorCPU ? Strings.MonitorCpuOn : Strings.MonitorCpuOff);
          else UpdateCheckedState("monitorGPUGroup", monitorGPU ? Strings.MonitorGpuOn : Strings.MonitorGpuOff);
          skipCheckedUpdate = true;
          return;
        }
        lock (powerGate) {
          if (isCpu) {
            monitorCPU = false; cpuTempReady = false; lastCpuTempMs = 0;
            rawPowerCPU = rawFrequencyCPU = CPUPower = CPUFrequency = 0f;
          } else {
            monitorGPU = false; gpuTempReady = false; lastGpuTempMs = 0;
            rawPowerGPU = rawFrequencyGPU = GPUPower = GPUFrequency = 0f;
          }
        }
        if (isCpu) SetCpuMonitorState(false);
        else SetGpuMonitorState(false);
        if (!monitorCPU && !monitorGPU) StopHardwareMonitor();
      }
      SaveConfig(isCpu ? "MonitorCPU" : "MonitorGPU");
      NotifyControlStateChanged();
    }

    static void UpdateSensorMenuTexts(int irTemp, int ambientTemp, int pchTemp, int vrTemp) {
      if (irSensorMenu != null) irSensorMenu.Text = $"{Strings.SysIRSensor}: {FormatSensorTemperature(irTemp)}";
      if (ambientSensorMenu != null) ambientSensorMenu.Text = $"{Strings.SysAmbient}: {FormatSensorTemperature(ambientTemp)}";
      if (pchSensorMenu != null) pchSensorMenu.Text = $"{Strings.SysPCH}: {FormatSensorTemperature(pchTemp)}";
      if (vrSensorMenu != null) vrSensorMenu.Text = $"{Strings.SysVR}: {FormatSensorTemperature(vrTemp)}";
    }

    static void ResetDBToNormal(bool enableDriver = false) {
      if (enableDriver) ChangeDBState(true);
      DBVersion = 2;
      Volatile.Write(ref countDB, 0);
      Volatile.Write(ref _dbUnlockActive, 0);
      SyncDbMenuState(true, "");
      SaveConfig("DBVersion");
      UpdateCheckedState("DBGroup", Strings.DbNormal);
      NotifyControlStateChanged();
      TryReplayDeferredPowerAutoSwitch();
    }

    static void CheckOnly(ToolStripMenuItem parent, ToolStripMenuItem target) {
      foreach (ToolStripMenuItem mi in parent.DropDownItems.OfType<ToolStripMenuItem>())
        mi.Checked = (mi == target);
    }

    static (string name, byte r, byte g, byte b)[] GetStaticColorPresets() => new (string, byte, byte, byte)[] {
      (Strings.LightingColorRed, 255, 0, 0), (Strings.LightingColorGreen, 0, 255, 0), (Strings.LightingColorBlue, 0, 0, 255),
      (Strings.LightingColorWhite, 255, 255, 255), (Strings.LightingColorCyan, 0, 255, 255), (Strings.LightingColorMagenta, 255, 0, 255),
      (Strings.LightingColorYellow, 255, 255, 0)
    };

    static (string name, byte id)[] GetDojoAnimEffects() => new (string, byte)[] {
      (Strings.LightingAnimColorCycle, 2), (Strings.LightingAnimStarlight, 3), (Strings.LightingAnimBreathing, 4),
      (Strings.LightingAnimWave, 6), (Strings.LightingAnimRaindrop, 7), (Strings.LightingAnimAudioPulse, 8),
      (Strings.LightingAnimConfetti, 9), (Strings.LightingAnimSun, 10), (Strings.LightingAnimSwipe, 11)
    };

    static void AddLightingUI(ToolStripMenuItem parentMenu, LightingDevice device, bool isKeyboard) {
      LightingControlInterface iface = isKeyboard ? kbControlInterface : lbControlInterface;
      LightingControlInterface CurrentIface() => isKeyboard ? kbControlInterface : lbControlInterface;

      // ── 协议选择 ───────────────────────────────────────────────────
      ToolStripMenuItem protocolMenu = new ToolStripMenuItem(Strings.LightingWmiProtocol);
      protocolMenu.DropDownItems.Add(new ToolStripMenuItem(Strings.LightingWmiTip) { Enabled = false });
      foreach (var proto in new[] {
        (Strings.LightingProtocolBasic, LightingControlInterface.BasicFourZone),
        (Strings.LightingProtocolDojo, LightingControlInterface.Dojo)
      }) {
        var local = proto;
        var item = new ToolStripMenuItem(local.Item1) { Checked = (iface == local.Item2) };
        item.Click += (s, e) => {
          if (isKeyboard) kbControlInterface = local.Item2; else lbControlInterface = local.Item2;
          CheckOnly(protocolMenu, item);
        };
        protocolMenu.DropDownItems.Add(item);
      }
      parentMenu.DropDownItems.Add(protocolMenu);
      parentMenu.DropDownItems.Add(new ToolStripSeparator());

      // ── 亮度 ────────────────────────────────────────────────────────
      ToolStripMenuItem brightnessMenu = new ToolStripMenuItem(Strings.LightingBrightness);
      byte currentBrightness = GetZoneBrightness();
      foreach (byte b in new byte[] { 0, 25, 50, 75, 100, 128, 228 }) {
        byte curB = b;
        var item = new ToolStripMenuItem($"{curB}%") { Checked = (curB == currentBrightness) };
        item.Click += (s, e) => { SetZoneBrightness(device, curB, CurrentIface()); CheckOnly(brightnessMenu, item); };
        brightnessMenu.DropDownItems.Add(item);
      }
      parentMenu.DropDownItems.Add(brightnessMenu);

      // ── 静态颜色 ────────────────────────────────────────────────────
      ToolStripMenuItem staticColorMenu = new ToolStripMenuItem(Strings.LightingStaticColor);
      var staticColors = GetStaticColorPresets();
      string[] zoneColorSel = isKeyboard ? zoneColorSel_Keyboard : zoneColorSel_LightBar;
      string globalColorSel = isKeyboard ? zoneGlobalColorSel_Keyboard : zoneGlobalColorSel_LightBar;

      void ApplyZoneColor(int? zoneIdx, System.Windows.Media.Color c, string presetName) {
        if (!zoneIdx.HasValue) {
          SetZoneStaticColor(device, new List<System.Windows.Media.Color> { c, c, c, c }, GetZoneBrightness(), CurrentIface());
          if (isKeyboard) { zoneGlobalColorSel_Keyboard = presetName; for (int z = 0; z < 4; z++) zoneColorSel_Keyboard[z] = presetName; }
          else { zoneGlobalColorSel_LightBar = presetName; for (int z = 0; z < 4; z++) zoneColorSel_LightBar[z] = presetName; }
        } else {
          var currentColors = GetZoneStaticColor()?.ToList();
          if (currentColors == null || currentColors.Count != 4)
            currentColors = Enumerable.Repeat(System.Windows.Media.Color.FromRgb(0, 0, 0), 4).ToList();
          currentColors[zoneIdx.Value] = c;
          SetZoneStaticColor(device, currentColors, GetZoneBrightness(), CurrentIface());
          if (isKeyboard) { zoneColorSel_Keyboard[zoneIdx.Value] = presetName; zoneGlobalColorSel_Keyboard = null; }
          else { zoneColorSel_LightBar[zoneIdx.Value] = presetName; zoneGlobalColorSel_LightBar = null; }
        }
      }

      ToolStripMenuItem BuildColorSubMenu(string title, int? zoneIdx, string currentSel) {
        var sub = new ToolStripMenuItem(title);
        foreach (var color in staticColors) {
          var local = color;
          var item = new ToolStripMenuItem(local.name) { Checked = (currentSel == local.name) };
          item.Click += (s, e) => { ApplyZoneColor(zoneIdx, System.Windows.Media.Color.FromRgb(local.r, local.g, local.b), local.name); CheckOnly(sub, item); };
          sub.DropDownItems.Add(item);
        }
        var customItem = new ToolStripMenuItem(Strings.LightingCustom);
        customItem.Click += (s, e) => {
          using (ColorDialog cd = new ColorDialog { FullOpen = true }) {
            if (cd.ShowDialog() == DialogResult.OK) {
              ApplyZoneColor(zoneIdx, System.Windows.Media.Color.FromRgb(cd.Color.R, cd.Color.G, cd.Color.B), null);
              CheckOnly(sub, null);
            }
          }
        };
        sub.DropDownItems.Add(new ToolStripSeparator());
        sub.DropDownItems.Add(customItem);
        return sub;
      }

      staticColorMenu.DropDownItems.Add(BuildColorSubMenu(Strings.LightingAllZones, null, globalColorSel));
      for (int i = 0; i < 4; i++)
        staticColorMenu.DropDownItems.Add(BuildColorSubMenu($"{Strings.LightingZone} {i + 1}", i, zoneColorSel[i]));
      parentMenu.DropDownItems.Add(staticColorMenu);

      // ── 动画效果 ─────────────────────────────────────────────────────
      if (supportAni) {
        ToolStripMenuItem animMenu = new ToolStripMenuItem(Strings.LightingAnimation);
        bool isDojo = iface == LightingControlInterface.Dojo;
        void ApplyAnim() => SetZoneAnimation(device, currentAnimEffect, currentAnimSpeed, currentAnimDirection, currentAnimTheme,
          currentAnimTheme == 4 ? GetZoneStaticColor()?.ToList() : null, GetZoneBrightness(), CurrentIface());

        void AddAnimChoices(string title, byte currentVal, Action<byte> setter, (string name, byte val)[] choices) {
          var sub = new ToolStripMenuItem(title);
          foreach (var ch in choices) {
            var local = ch;
            var item = new ToolStripMenuItem(local.name) { Checked = (local.val == currentVal) };
            item.Click += (s, e) => { setter(local.val); ApplyAnim(); CheckOnly(sub, item); };
            sub.DropDownItems.Add(item);
          }
          animMenu.DropDownItems.Add(sub);
        }

        var anims = isDojo ? GetDojoAnimEffects() : new (string, byte)[] { (Strings.LightingAnimColorCycle, 2), (Strings.LightingAnimBreathing, 4) };
        AddAnimChoices(Strings.LightingEffect, currentAnimEffect, v => currentAnimEffect = v, anims);
        AddAnimChoices(Strings.LightingSpeed, currentAnimSpeed, v => currentAnimSpeed = v,
          new[] { (Strings.LightingSpeedSlow, (byte)0), (Strings.LightingSpeedMedium, (byte)1), (Strings.LightingSpeedFast, (byte)2) });
        if (isDojo) {
          AddAnimChoices(Strings.LightingDirection, currentAnimDirection, v => currentAnimDirection = v,
            new[] { (Strings.LightingDirLeft, (byte)0), (Strings.LightingDirRight, (byte)1) });
          AddAnimChoices(Strings.LightingTheme, currentAnimTheme, v => currentAnimTheme = v,
            new[] { (Strings.LightingThemeGalaxy, (byte)0), (Strings.LightingThemeVolcano, (byte)1), (Strings.LightingThemeJungle, (byte)2), (Strings.LightingThemeOcean, (byte)3), (Strings.LightingThemeCustom, (byte)4) });
        }
        parentMenu.DropDownItems.Add(animMenu);
      }
    }

    static void WithPerKeyKeyboard(Action<int> work, Action onSuccess) {
      int handle = OpenPerKeyKeyboard();
      if (handle <= 0) {
        MessageBox.Show(DialogOwner, Strings.KeyboardConnectFail, Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
        return;
      }
      try { work(handle); onSuccess(); }
      catch (Exception ex) { Logger.Error(ex.Message); }
      finally { CloseDeviceAsync(handle).Wait(); }
    }

    static void AddPerKeyLightingUI(ToolStripMenuItem parentMenu) {
      var staticColorMenu = new ToolStripMenuItem(Strings.LightingPerKeyStaticColor);
      foreach (var cp in GetStaticColorPresets()) {
        var localCp = cp;
        var cpItem = new ToolStripMenuItem(localCp.name) { Checked = (perKeyStaticColorSel == localCp.name) };
        cpItem.Click += (s, e) => WithPerKeyKeyboard(handle => {
          const int keyCount = 144;
          var r = new byte[keyCount]; var g = new byte[keyCount]; var b = new byte[keyCount];
          for (int i = 0; i < keyCount; i++) { r[i] = localCp.r; g[i] = localCp.g; b[i] = localCp.b; }
          SetPerKeyStaticColor(handle, r, g, b).Wait();
          StorePerKeyToFlash(handle).Wait();
        }, () => { perKeyStaticColorSel = localCp.name; perKeyAnimationSel = null; CheckOnly(staticColorMenu, cpItem); });
        staticColorMenu.DropDownItems.Add(cpItem);
      }
      parentMenu.DropDownItems.Add(staticColorMenu);

      var animMenu = new ToolStripMenuItem(Strings.LightingPerKeyAnimation);
      var mcuMap = new Dictionary<byte, byte> { { 2, 7 }, { 3, 2 }, { 4, 8 }, { 6, 10 }, { 7, 13 }, { 9, 14 }, { 10, 15 }, { 11, 16 } };
      foreach (var a in GetDojoAnimEffects()) {
        var localA = a;
        var animItem = new ToolStripMenuItem(localA.name) { Checked = (perKeyAnimationSel == localA.name) };
        animItem.Click += (s, e) => WithPerKeyKeyboard(handle => {
          var setting = new LightingSetting {
            Effect = mcuMap.TryGetValue(localA.id, out byte eff) ? eff : (byte)4,
            LedSpeed = 1, Direction = 0, Brightness = 100, ColorNumber = 4, ShowMode = 0
          };
          SetPerKeyAnimation(handle, setting).Wait();
        }, () => { perKeyAnimationSel = localA.name; perKeyStaticColorSel = null; CheckOnly(animMenu, animItem); });
        animMenu.DropDownItems.Add(animItem);
      }
      parentMenu.DropDownItems.Add(animMenu);

      var brightMenu = new ToolStripMenuItem(Strings.LightingPerKeyBrightness);
      for (int b = 0; b <= 100; b += 25) {
        byte curB = (byte)b;
        var brightItem = new ToolStripMenuItem($"{b}%") { Checked = (perKeyBrightnessSel == curB) };
        brightItem.Click += (s, e) => WithPerKeyKeyboard(
          handle => SetPerKeyBrightness(handle, curB).Wait(),
          () => { perKeyBrightnessSel = curB; CheckOnly(brightMenu, brightItem); });
        brightMenu.DropDownItems.Add(brightItem);
      }
      parentMenu.DropDownItems.Add(brightMenu);
    }

    private static FanCurveForm activeFanCurveEditor;
    private static string activeFanCurveEditorPath;

    static string GetFanCurveEditorTitle(string fileName) {
      string modeName;
      string fileKey = Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
      if (fileKey == "silent") modeName = Strings.FanSilentMode;
      else if (fileKey == "cool") modeName = Strings.FanCoolMode;
      else modeName = Strings.FanCustomMode;

      return $"{modeName}" + Strings.FanCurveEditorTitle;
    }

    static void CloseAllOpenForms() {
      var openForms = Application.OpenForms.Cast<Form>().ToList();
      foreach (Form form in openForms) {
        if (form == null || form.IsDisposed) continue;
        try {
          form.Close();
        } catch (Exception ex) {
          Logger.Error($"Failed to close open form '{form.Text}': {ex.Message}");
        }
      }
    }

    static void CloseOpenTrayMenus(ToolStripDropDown dropDown) {
      if (dropDown == null) return;

      foreach (ToolStripItem item in dropDown.Items) {
        var menuItem = item as ToolStripMenuItem;
        if (menuItem != null && menuItem.HasDropDownItems) {
          CloseOpenTrayMenus(menuItem.DropDown);
        }
      }

      if (dropDown.Visible) {
        try {
          dropDown.Close(ToolStripDropDownCloseReason.CloseCalled);
        } catch {
        }
      }
    }

    static void SyncMenuStatesFromMemory() {
      if (trayIcon?.ContextMenuStrip == null) return;
      if (fanControlMenu != null && !fanControlMenu.IsDisposed) {
        fanControlMenu.Enabled = !IsFanCleaning;
      }
      if (performanceControlMenu != null && !performanceControlMenu.IsDisposed) {
        bool dbBusy = IsDbUnlockBusy;
        performanceControlMenu.Enabled = !dbBusy;
        performanceControlMenu.ToolTipText = dbBusy
          ? (string.IsNullOrEmpty(dbLockReason) ? Strings.UnavailableReasonTip(Volatile.Read(ref countDB) + 1) : dbLockReason)
          : "";
      }

      var presetItem = FindMenuItemByName(trayIcon.ContextMenuStrip.Items, currentPreset);
      if (presetItem != null) UpdateCheckedState("presetsGroup", null, presetItem);

      if (activeCurve != null && libraryMenu != null)
        UpdateCheckedState("fanTableGroup", null, libraryMenu);
      else
        UpdateCheckedState("fanTableGroup", fanTable == "silent" ? Strings.FanSilentMode : fanTable == "custom" ? Strings.FanCustomMode : Strings.FanCoolMode);

      if (fanControl == "auto") UpdateCheckedState("fanControlGroup", Strings.FanAuto);
      else if (fanControl.Contains("max")) UpdateCheckedState("fanControlGroup", Strings.FanMax);
      else if (TryParseSuffixedInt(fanControl, " RPM", 0, 12000, out int rpmVal)) {
        UpdateCheckedState("fanControlGroup", Strings.SetFanSpeedSlider);
        SyncTraySlider(fanTrackBar, fanValueLabel, rpmVal / 100, v => $"{v * 100} RPM");
      }

      string sensText = tempSensitivity == "realtime" ? Strings.FanRespRealtime
        : tempSensitivity == "medium" ? Strings.FanRespMedium
        : tempSensitivity == "low" ? Strings.FanRespLow : Strings.FanRespHigh;
      UpdateCheckedState("tempSensitivityGroup", sensText);
      UpdateCheckedState("autoFanProtectGroup", autoFanProtect == "on" ? Strings.FanAutoProtectOn : Strings.FanAutoProtectOff);

      if (cpuPower == "null") UpdateCheckedState("cpuPowerGroup", Strings.NotSet);
      else if (cpuPower == "max") {
        UpdateCheckedState("cpuPowerGroup", Strings.SetCpuPowerSlider);
        SyncTraySlider(cpuPowerTrackBar, cpuPowerValueLabel, 254, v => $"{v} W");
      } else if (TryParseSuffixedInt(cpuPower, " W", 5, 254, out int cpuW)) {
        UpdateCheckedState("cpuPowerGroup", Strings.SetCpuPowerSlider);
        SyncTraySlider(cpuPowerTrackBar, cpuPowerValueLabel, cpuW, v => $"{v} W");
      }

      if (tppPower == "null") UpdateCheckedState("tppPowerGroup", Strings.NotSet);
      else if (tppPower == "max") {
        UpdateCheckedState("tppPowerGroup", Strings.SetTppSlider);
        SyncTraySlider(tppTrackBar, tppValueLabel, 254, v => $"{v} W");
      } else if (TryParseSuffixedInt(tppPower, " W", 20, 254, out int tppW)) {
        UpdateCheckedState("tppPowerGroup", Strings.SetTppSlider);
        SyncTraySlider(tppTrackBar, tppValueLabel, tppW, v => $"{v} W");
      }

      UpdateCheckedState("tgpPowerGroup", tgpPower == "on" ? Strings.Enable : Strings.Disable);
      UpdateCheckedState("ppabPowerGroup", ppabPower == "on" ? Strings.Enable : Strings.Disable);
      UpdateCheckedState("dStateGroup", dState == "low" ? Strings.LowPower : Strings.Standard);

      if (iccMax == "null") UpdateCheckedState("iccMaxGroup", Strings.NotSet);
      else UpdateCheckedState("iccMaxGroup", iccMax);

      if (acLoadline == "null") UpdateCheckedState("acLoadLineGroup", Strings.NotSet);
      else if (int.TryParse(acLoadline, out int llVal) && llVal >= 1)
        UpdateCheckedState("acLoadLineGroup", (180 - 10 * llVal).ToString());

      if (hasNVIDIAGpu) {
        UpdateCheckedState("graphicsModeGroup", GfxModeRawName(NvGraphicsMode));
        UpdateCheckedState("DBGroup", DBVersion == 1 ? Strings.DbUnlocked : Strings.DbNormal);

        if (gpuCoreOverclockTrackBar != null) {
          int coreIdx = gpuCoreOverclock >= 0 ? Math.Max(gpuCoreOverclockTrackBar.Minimum, Math.Min(gpuCoreOverclockTrackBar.Maximum, gpuCoreOverclock / 15)) : 0;
          SyncTraySlider(gpuCoreOverclockTrackBar, gpuCoreOverclockValueLabel, coreIdx, v => $"{v * 15} MHz");
        }
        UpdateCheckedState("gpuCoreOverclockGroup", gpuCoreOverclock < 0 ? Strings.NotSet : Strings.SetGpuCoreOverclockSlider);

        if (gpuMemoryOverclockTrackBar != null) {
          int memIdx = gpuMemoryOverclock >= 0 ? Math.Max(gpuMemoryOverclockTrackBar.Minimum, Math.Min(gpuMemoryOverclockTrackBar.Maximum, gpuMemoryOverclock / 100)) : 0;
          SyncTraySlider(gpuMemoryOverclockTrackBar, gpuMemoryOverclockValueLabel, memIdx, v => $"{v * 100} MHz");
        }
        UpdateCheckedState("gpuMemoryOverclockGroup", gpuMemoryOverclock < 0 ? Strings.NotSet : Strings.SetGpuMemoryOverclockSlider);

        if (gpuClockTrackBar != null) {
          if (gpuClock < gpuClockTrackBar.Minimum * 10) {
            UpdateCheckedState("gpuClockGroup", Strings.Unlimited);
          } else {
            SyncTraySlider(gpuClockTrackBar, gpuClockValueLabel, gpuClock / 10, v => $"{v * 10} MHz");
            UpdateCheckedState("gpuClockGroup", Strings.SetGpuClockSlider);
          }
        }

        EnsureFrameRateMap();
        if (maxFrameRate >= 0) {
          SyncTraySlider(maxFrameRateTrackBar, maxFrameRateValueLabel, FrameRateToIndex(maxFrameRate), v => { int fps = IndexToFrameRate(v); return fps > 0 ? $"{fps} FPS" : Strings.Unlimited; });
          UpdateCheckedState("maxFrameRateGroup", Strings.SetMaxFrameRateSlider);
        } else {
          UpdateCheckedState("maxFrameRateGroup", Strings.NotSet);
        }
      }

      UpdateCheckedState("monitorCPUGroup", monitorCPU ? Strings.MonitorCpuOn : Strings.MonitorCpuOff);
      if (hasNVIDIAGpu) UpdateCheckedState("monitorGPUGroup", monitorGPU ? Strings.MonitorGpuOn : Strings.MonitorGpuOff);
      UpdateCheckedState("monitorFanGroup", monitorFan ? Strings.MonitorFanOn : Strings.MonitorFanOff);
      UpdateCheckedState("monitorRefreshGroup", monitorRefreshRate == "high" ? Strings.MonitorRefreshHigh : Strings.MonitorRefreshLow);
      UpdateCheckedState("tempDisplayGroup", tempDisplayMode == "raw" ? Strings.TempRaw : Strings.TempSmoothed);
      UpdateMonitorMetricCheckedStates();

      UpdateCheckedState("floatingBarGroup", floatingBar == "on" ? Strings.FloatingShow : Strings.FloatingHide);
      SyncTraySlider(textSizeTrackBar, textSizeLabel, textSize / 4, v => $"{v * 4}");
      UpdateCheckedState("omenKeyGroup", GetOmenKeyActionMenuText(omenKey));
      UpdateCheckedState("customIconGroup", customIcon == "custom" ? Strings.IconCustom : customIcon == "dynamic" ? Strings.IconDynamic : Strings.IconOriginal);
      UpdateCheckedState("dataLocalizeGroup", dataLocalize == "on" ? Strings.Enable : Strings.Disable);
      UpdateCheckedState("autoStartGroup", autoStart == "on" ? Strings.Enable : Strings.Disable);
      RestoreLanguageChecked();
    }

    static void RefreshMenu() {
      if (trayIcon == null || trayIcon.ContextMenuStrip == null) return;
      CloseOpenTrayMenus(trayIcon.ContextMenuStrip);
      BuildTrayMenu(trayIcon.ContextMenuStrip);
      SyncMenuStatesFromMemory();
    }

    // Generalized fan curve editor: handles cool.txt, silent.txt, and custom.txt.
    // "Save & Apply" saves the file, switches fanTable to the corresponding mode, reloads it, and updates checkmarks.
    static void ShowFanCurveEditor(string fileName) {
      string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
      string filePath = Path.Combine(baseDirectory, fileName);
      bool isSilent = fileName.IndexOf("silent", StringComparison.OrdinalIgnoreCase) >= 0;
      string windowTitle = GetFanCurveEditorTitle(fileName);

      try {
        if (activeFanCurveEditor != null && !activeFanCurveEditor.IsDisposed) {
          if (string.Equals(activeFanCurveEditorPath, filePath, StringComparison.OrdinalIgnoreCase)) {
            ActivateForm(activeFanCurveEditor);
            return;
          }

          var oldEditor = activeFanCurveEditor;
          try { oldEditor.Close(); }
          catch { ActivateForm(oldEditor); return; }
          if (!oldEditor.IsDisposed) {
            // User declined discarding unsaved changes — keep single-instance reference & editing guard intact.
            ActivateForm(oldEditor);
            return;
          }
          if (ReferenceEquals(activeFanCurveEditor, oldEditor)) {
            activeFanCurveEditor = null;
            activeFanCurveEditorPath = null;
          }
        }

        FanCurveProfile initialProfile;
        if (File.Exists(filePath)) {
          initialProfile = FanCurveProfile.Load(filePath);
        } else {
          initialProfile = CreateDefaultFanCurveProfile(isSilent);
        }

        int cpuMaximum = maxCPUTemp ?? 100;
        int gpuMaximum = maxGPUTemp ?? 90;
        int detectedMaximum = platformMaxFanSpeed ?? 5600;
        int fanMaximum = Math.Max(1000, (int)(Math.Ceiling(detectedMaximum * 1.1 / 100D) * 100D));
        string openedPreset = currentPreset;
        int openedSwitchVer = Volatile.Read(ref presetSwitchVersion);
        ReadPersistedCurveBinding(openedPreset, out string openedBoundId, out _);
        var editor = new FanCurveForm(initialProfile, cpuMaximum, gpuMaximum, fanMaximum, filePath, windowTitle);
        activeFanCurveEditor = editor;
        activeFanCurveEditorPath = filePath;

        editor.FormClosed += (sender, args) => {
          if (ReferenceEquals(activeFanCurveEditor, editor)) {
            activeFanCurveEditor = null;
            activeFanCurveEditorPath = null;
          }

          if (editor.EditorResult == FanCurveEditorResult.SavedAndApplied) {
            string fanTableKey = System.IO.Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant();
            if (currentPreset != openedPreset || openedSwitchVer != Volatile.Read(ref presetSwitchVersion)) {
              // 预设在编辑期间已切换：文件已落盘，不再误解绑新预设的曲线库绑定；仅当新预设正使用同名原版曲线时刷新内存曲线
              if (activeCurve == null && fanTable == fanTableKey &&
                  TryReadValidatedOriginalCurve(fileName, out FanCurveProfile reloaded, out _, out _)) {
                originalCurveWarning = null;
                LoadFanConfigFromProfile(reloaded);
                NotifyControlStateChanged();
              }
              return;
            }
            var res = ApplyFanTableShared(fanTableKey, openedPreset, openedSwitchVer, openedBoundId, enforceExpectedCurveId: true);
            if (!res.Ok) {
              StudioDialog.Show(DialogOwner, res.Message ?? Strings.FanCurveLoadFailed, Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
          }
        };
        editor.Show();
        editor.BringToFront();
        editor.Activate();
      } catch (Exception ex) when (
          ex is IOException ||
          ex is UnauthorizedAccessException ||
          ex is InvalidDataException) {
        if (ReferenceEquals(activeFanCurveEditor, null)) {
          activeFanCurveEditorPath = null;
        }
        MessageBox.Show(
            Application.OpenForms.OfType<HelpForm>().FirstOrDefault(),
            Strings.FanCurveLoadFailed + Environment.NewLine + ex.Message,
            Strings.Error,
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
      }
    }


    static bool ApplyCustomFanConfig() {
      var res = ApplyFanTableShared("custom");
      if (!res.Ok) {
        StudioDialog.Show(DialogOwner, res.Message ?? Strings.FanCurveLoadFailed, Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
      }
      return res.Ok;
    }

    static ToolStripMenuItem CreateMenuItem(string text, string group, EventHandler action, bool isChecked, string toolTip = null) {
      var item = new ToolStripMenuItem(text) {
        Tag = group,
        Checked = isChecked, // Set initial checked state
        ToolTipText = toolTip   // 设置提示文本
      };
      item.Click += (s, e) => {
        if (item.Text == Strings.DbUnlocked) {
          if (IsAbove50Series()) {
            MessageBox.Show(DialogOwner, Strings.DbNo50Series, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ResetDBToNormal(); return;
          }
          if (!powerOnline) {
            MessageBox.Show(DialogOwner, Strings.PleaseConnectAC, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ResetDBToNormal(); return;
          }
          if (!CheckDBVersion(1)) { ResetDBToNormal(); return; }
          if (MessageBox.Show(DialogOwner, Strings.PerfDbUnlockWarning, Strings.DbUnlockTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) {
            DBVersion = 1;
            ChangeDBVersion(DBVersion);
            Volatile.Write(ref _dbUnlockActive, 1);
            Volatile.Write(ref countDB, countDBInit);
            ChangeDBState(true);
            SetGpuPowerState(true, true);
            SyncDbMenuState(false, Strings.UnavailableReasonTip(countDBInit + 1));
            SaveConfig("DBVersion");
            NotifyControlStateChanged();
          } else {
            return;
          }
        }
        if (item.Text == Strings.DbNormal && !CheckDBVersion(2))
          return;
        if (item.Text == Strings.IconCustom && !CheckCustomIcon())
          return;

        action(s, e); // Perform the original action
        if (group != null) {
          if (skipCheckedUpdate) {
            skipCheckedUpdate = false;
          } else {
            UpdateCheckedState(group, null, item);
          }
        }
      };
      return item;
    }

    /// <summary>
    /// 将 GetSensorTemperature 的返回值格式化为显示字符串。
    /// &lt;= 0 → 不支持；== 1 → 连接断开；其他 → "xx°C"
    /// </summary>
    static string FormatSensorTemperature(int value) {
      if (value <= 0) return Strings.SysSensorUnsupported;
      if (value == 1) return Strings.SysSensorDisconnected;
      return $"{value} ℃";
    }

    static IEnumerable<ToolStripMenuItem> EnumerateMenuItems(ToolStripItemCollection items) {
      foreach (ToolStripMenuItem item in items.OfType<ToolStripMenuItem>()) {
        yield return item;
        if (item.HasDropDownItems) {
          foreach (var child in EnumerateMenuItems(item.DropDownItems)) yield return child;
        }
      }
    }

    static ToolStripMenuItem FindExactMenuItem(string group, string itemText) {
      if (trayIcon?.ContextMenuStrip == null) return null;
      return EnumerateMenuItems(trayIcon.ContextMenuStrip.Items)
        .FirstOrDefault(i => i.Text == itemText && string.Equals(i.Tag as string, group));
    }

    static void UpdateCheckedState(string group, string itemText = null, ToolStripMenuItem menuItemToCheck = null) {
      if (trayIcon?.ContextMenuStrip == null) return;
      if (menuItemToCheck == null) {
        menuItemToCheck = FindExactMenuItem(group, itemText) ?? FindMenuItem(trayIcon.ContextMenuStrip.Items, itemText);
        if (menuItemToCheck == null) return;
      }
      foreach (var menuItem in EnumerateMenuItems(trayIcon.ContextMenuStrip.Items)) {
        if (menuItem.Tag as string == group) menuItem.Checked = (menuItem == menuItemToCheck);
      }
    }

    static void SetMenuItemChecked(string group, string itemText, bool isChecked) {
      var menuItem = FindExactMenuItem(group, itemText);
      if (menuItem != null) menuItem.Checked = isChecked;
    }

    static ToolStripMenuItem FindMenuItem(ToolStripItemCollection items, string itemText) {
      return EnumerateMenuItems(items).FirstOrDefault(i => i.Text == itemText);
    }

    static void RestoreLanguageChecked() {
      string targetText = appLanguage == "zh-TW" ? Strings.LangTraditional
        : appLanguage == "en" ? Strings.LangEnglish : Strings.LangSimplified;
      UpdateCheckedState("languageGroup", targetText);
    }
  }
}
