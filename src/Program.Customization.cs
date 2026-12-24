using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace OmenSuperHub {
  static partial class Program {
    static bool movingOverlay;
    static ToolStripMenuItem libraryMenu;
    static CurveLibraryForm libraryDialog;
    static volatile CurveEntry activeCurve;
    static string activeCurveName => activeCurve?.Name;
    static volatile string curveError;
    static int CurveCpuMax => Math.Max(100, maxCPUTemp ?? 100);
    static int CurveGpuMax => Math.Max(90, maxGPUTemp ?? 90);
    static int CurveFanMax => (int)Math.Ceiling((platformMaxFanSpeed ?? 5600) * 1.1 / 100d) * 100;
    static string cachedCurveDir;
    static byte[] cachedCurveBytes, curveReadBuf;
    static int cachedCurveLen;
    static int cachedCurveCpuMax, cachedCurveGpuMax, cachedCurveFanMax;
    static CurveLibrary cachedCurveLib;

    static CurveLibrary ReadCurveLibrary() {
      return new CurveLibrary(AppDomain.CurrentDomain.BaseDirectory, false, CurveCpuMax, CurveGpuMax, CurveFanMax);
    }

    static bool BytesEqual(byte[] a, byte[] b, int len) {
      if (a == null || b == null || a.Length < len || b.Length < len) return false;
      for (int i = 0; i < len; i++) if (a[i] != b[i]) return false;
      return true;
    }

    static CurveLibrary ReadCurveLibraryFast() {
      string dir = AppDomain.CurrentDomain.BaseDirectory;
      int cMax = CurveCpuMax, gMax = CurveGpuMax, fMax = CurveFanMax;
      int len = CurveLibrary.ReadRawBytes(dir, ref curveReadBuf);
      if (len < 0) {
        cachedCurveLib = null;
        cachedCurveLen = -1;
        return null;
      }
      if (cachedCurveLib != null &&
          cachedCurveLen == len &&
          cachedCurveCpuMax == cMax && cachedCurveGpuMax == gMax && cachedCurveFanMax == fMax &&
          string.Equals(cachedCurveDir, dir, StringComparison.OrdinalIgnoreCase) &&
          BytesEqual(cachedCurveBytes, curveReadBuf, len)) {
        return cachedCurveLib;
      }
      var parsed = CurveLibrary.ParseCustomOnly(dir, curveReadBuf, len, cMax, gMax, fMax);
      if (cachedCurveBytes == null || cachedCurveBytes.Length < len) cachedCurveBytes = new byte[Math.Max(256, len)];
      Buffer.BlockCopy(curveReadBuf, 0, cachedCurveBytes, 0, len);
      cachedCurveLen = len;
      cachedCurveDir = dir;
      cachedCurveCpuMax = cMax;
      cachedCurveGpuMax = gMax;
      cachedCurveFanMax = fMax;
      cachedCurveLib = parsed;
      return parsed;
    }

    static void InvalidateCurveCache() {
      cachedCurveLib = null;
      cachedCurveLen = -1;
    }

    static void LoadBoundCurve(CurveEntry curve) {
      if (curve == null) throw new InvalidDataException("未找到指定的曲线。");
      FanCurveProfile.ValidateSafeCurve(curve.RawProfile);
      LoadFanConfigFromProfile(curve.RawProfile);
      activeCurve = curve;
      curveError = null;
      originalCurveWarning = null;
      if (libraryMenu != null) UpdateCheckedState("fanTableGroup", null, libraryMenu);
    }

    static void LoadFallbackFanCurve() {
      activeCurve = null;
      string fallback = fanTable == "silent" ? "silent" : fanTable == "custom" ? "custom" : "cool";
      LoadFanConfig(fallback + ".txt");
      if (libraryMenu != null)
        UpdateCheckedState("fanTableGroup", fallback == "silent" ? Strings.FanSilentMode :
          fallback == "custom" ? Strings.FanCustomMode : Strings.FanCoolMode);
    }

    // Keep the user's original FanTable values intact for unbind and rollback.
    static void RestoreFanCurve() {
      activeCurve = null;
      curveError = null;
      if (CurveLibrary.Slots.Contains(currentPreset) && IntegratedEntry.IsInteractiveSession()) {
        try {
          var lib = ReadCurveLibraryFast();
          var entry = lib?.Find(lib.Binding(currentPreset));
          if (entry != null) { LoadBoundCurve(entry); return; }
        } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) {
          InvalidateCurveCache();
          curveError = ex.Message;
          Logger.Error("FanCurves.json: " + ex.Message);
        }
      }
      LoadFallbackFanCurve();
    }

    static void ReadPersistedCurveBinding(string slot, out string curveId, out string curveName) {
      curveId = null;
      curveName = null;
      if (!CurveLibrary.Slots.Contains(slot) || !IntegratedEntry.IsInteractiveSession()) return;
      try {
        var lib = ReadCurveLibraryFast();
        string id = lib?.Binding(slot);
        if (!string.IsNullOrEmpty(id)) {
          curveId = id;
          curveName = lib.Find(id)?.Name ?? id;
        }
      } catch {
        // Keep activeCurve fallback if library file is temporarily unreadable.
        if (activeCurve != null && slot == currentPreset) {
          curveId = activeCurve.Id;
          curveName = activeCurve.Name;
        }
      }
    }

    static bool TryRestoreCurveBindingCompensation(string slot, string previousCurveId, out string error) {
      error = null;
      if (string.IsNullOrEmpty(previousCurveId) || !CurveLibrary.Slots.Contains(slot)) {
        error = "无效的原绑定槽位或曲线 ID。";
        return false;
      }
      try {
        InvalidateCurveCache();
        var lib = ReadCurveLibraryFast();
        if (lib == null) {
          error = "未找到曲线库文件 FanCurves.json。";
          return false;
        }
        if (lib.Find(previousCurveId) == null) {
          error = "原绑定曲线已不存在。";
          return false;
        }
        if (!lib.RestoreBindingRaw(slot, previousCurveId)) {
          error = "该预设已被绑定为其他曲线，未覆盖新绑定。";
          return false;
        }
        InvalidateCurveCache();
        var verify = ReadCurveLibraryFast();
        if (!string.Equals(verify?.Binding(slot), previousCurveId, StringComparison.Ordinal)) {
          error = "回读验证未命中原绑定 ID。";
          return false;
        }
        return true;
      } catch (Exception ex) {
        InvalidateCurveCache();
        error = ex.Message;
        Logger.Error("FanCurves.json rollback failed: " + ex.Message);
        return false;
      }
    }

    static void BindFanCurve(CurveLibrary lib, string slot, string id) {
      CurveEntry target = id == null ? null : lib.Find(id);
      FanCurveProfile fallbackProfile = null;
      bool needsLegacyMigration = false;
      string fallbackKey = fanTable == "silent" ? "silent" : fanTable == "custom" ? "custom" : "cool";

      if (id != null) {
        if (target == null) throw new InvalidDataException("未找到指定的曲线。");
        FanCurveProfile.ValidateSafeCurve(target.RawProfile);
      } else if (slot == currentPreset) {
        // Transactional guard (P1-05-A): read & validate original fallback curve BEFORE clearing disk binding.
        if (!TryReadValidatedOriginalCurve(fallbackKey + ".txt", out fallbackProfile, out needsLegacyMigration, out string readErr))
          throw new InvalidDataException(readErr ?? "无法加载预设原曲线，已保留当前曲线库绑定。");
      }

      lib.Bind(slot, id);
      InvalidateCurveCache();
      if (slot != currentPreset) return;
      curveError = null;
      originalCurveWarning = null;
      if (id == null) {
        activeCurve = null;
        LoadFanConfigFromProfile(fallbackProfile);
        if (needsLegacyMigration)
          TryAtomicMigrateLegacyCurve(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fallbackKey + ".txt"), fallbackProfile);
        if (libraryMenu != null)
          UpdateCheckedState("fanTableGroup", fallbackKey == "silent" ? Strings.FanSilentMode :
            fallbackKey == "custom" ? Strings.FanCustomMode : Strings.FanCoolMode);
      } else {
        LoadBoundCurve(target);
      }
      NotifyControlStateChanged();
    }

    // Match OSH's saved "cool" fallback without deleting a shared curve or
    // clearing another preset's assignment. Only run after cooling has started.
    static void ReleaseProtectedCurve(string slot, CurveEntry previous) {
      if (previous == null || !CurveLibrary.Slots.Contains(slot)) return;
      try {
        var lib = ReadCurveLibraryFast();
        if (lib != null && lib.Binding(slot) == previous.Id) {
          lib.Bind(slot, null);
          InvalidateCurveCache();
        }
      } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) {
        InvalidateCurveCache();
        Logger.Error("FanCurves.json: 无法保存高温保护后的曲线分配更改。" + ex.Message);
      }
    }

    static bool TrySelectOriginalCurve(out string error, out string previousCurveId, string expectedCurveId = null, bool enforceExpectedCurveId = false) {
      error = null;
      previousCurveId = null;
      if (!CurveLibrary.Slots.Contains(currentPreset)) {
        if (enforceExpectedCurveId && !string.IsNullOrEmpty(expectedCurveId)) {
          error = "当前预设已不再绑定目标曲线，操作已取消。";
          return false;
        }
        activeCurve = null;
        curveError = null;
        return true;
      }
      try {
        // Always check persisted binding in FanCurves.json (even if activeCurve is null after a rejected/fallback load, P1-04).
        var lib = ReadCurveLibraryFast();
        string persistedId = lib?.Binding(currentPreset);
        if (enforceExpectedCurveId && !string.Equals(persistedId, expectedCurveId, StringComparison.Ordinal)) {
          error = "曲线绑定已变更，本次解绑已取消，请确认后重试。";
          return false;
        }
        previousCurveId = persistedId;
        if (!string.IsNullOrEmpty(persistedId)) {
          lib.Bind(currentPreset, null);
          InvalidateCurveCache();
        }
        activeCurve = null;
        curveError = null;
        return true;
      } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) {
        InvalidateCurveCache();
        error = ex.Message;
        return false;
      }
    }

    static bool SelectOriginalCurve() {
      if (TrySelectOriginalCurve(out string error, out _)) return true;
      StudioDialog.Show(DialogOwner, error, "无法解除曲线分配", MessageBoxButtons.OK, MessageBoxIcon.Warning);
      return false;
    }

    static void OpenCurveLibrary() {
      if (libraryDialog != null && !libraryDialog.IsDisposed) {
        if (libraryDialog.WindowState == FormWindowState.Minimized)
          libraryDialog.WindowState = FormWindowState.Normal;
        libraryDialog.Activate();
        return;
      }
      CurveLibraryForm current = null;
      try {
        var lib = ReadCurveLibrary();
        var slots = CurveLibrary.Slots.ToDictionary(k => k, GetPresetDisplayName);
        using (var dialog = new CurveLibraryForm(lib, slots, currentPreset,
            (slot,id) => BindFanCurve(lib,slot,id), CurveCpuMax,CurveGpuMax,CurveFanMax,false)) {
          current = libraryDialog = dialog;
          dialog.ShowDialog(DialogOwner);
        }
        InvalidateCurveCache();
        var entry = lib.Find(lib.Binding(currentPreset));
        if (entry != null && entry.Id == activeCurve?.Id) activeCurve = entry;
      } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) {
        StudioDialog.Show(DialogOwner, ex.Message, "风扇曲线库", MessageBoxButtons.OK, MessageBoxIcon.Warning);
      } finally {
        if (current != null && ReferenceEquals(libraryDialog, current)) libraryDialog = null;
      }
    }

    static void AddLibraryMenu(ToolStripMenuItem parent) {
      libraryMenu = new ToolStripMenuItem("风扇曲线库…") { Tag = "fanTableGroup", Checked = activeCurve != null };
      libraryMenu.Click += (s,e) => OpenCurveLibrary();
      parent.DropDownItems.Add(libraryMenu);
      var quick = new ToolStripMenuItem("快速切换曲线");
      quick.DropDownItems.Add("正在读取…");
      parent.DropDownItems.Add(quick);
      quick.DropDownOpening += (s,e) => {
        var slot = currentPreset;
        CurveQuickMenu.Populate(quick, slot, () => ReadCurveLibraryFast() ?? ReadCurveLibrary(), (lib,id) => {
          if (slot != currentPreset) throw new InvalidDataException("当前预设已切换，请重新打开菜单。");
          BindFanCurve(lib,slot,id);
        });
      };
      parent.DropDownOpening += (s,e) => {
        quick.Enabled = CurveLibrary.Slots.Contains(currentPreset);
        quick.ToolTipText = quick.Enabled ? "只更改当前预设的曲线分配。" : "请先切换到自定义预设。";
        if (activeCurve != null) UpdateCheckedState("fanTableGroup", null, libraryMenu);
        libraryMenu.Text = activeCurveName == null ? "风扇曲线库…" :
          "风扇曲线库  ·  " + activeCurveName.Replace("&","&&");
        if (curveError != null) libraryMenu.Text += "（读取失败，已用原曲线）";
        libraryMenu.ToolTipText = curveError ?? "复制、编辑和分配独立曲线。选择上方原曲线可解除当前分配。";
      };
    }

    static void MoveOverlay() {
      if (movingOverlay || monitorSleeping || monitorClosing) return;
      movingOverlay = true;
      CloseFloatingForm();
      try {
        var reading = lastReading ?? new MonitorSample { Ram = MonitorSample.MemoryLoad() };
        if (OverlayPlacement.TryMoveLayout(MonitorOverlay.NamedSample(reading, GetCurrentPresetDisplayName()),
                                    floatingBarLoc, GetFloatingScreen(), textSize, phaseStore?.Value.For(currentPreset),
                                    out string location, out string screen)) {
          floatingBarLoc = location;
          floatingBarScreen = screen;
          SaveConfig("FloatingBarScreen");
          SaveConfig("FloatingBarLoc");
          NotifyControlStateChanged();
        }
      } finally {
        movingOverlay = false;
        ShowFloatingForm();
      }
    }

    static void ChooseOverlayStyle() {
      using(var dialog=new OverlayStyleForm(floatingBarBg,textSize,false)) {
        if(dialog.ShowDialog(DialogOwner)!=DialogResult.OK || dialog.Selection==floatingBarBg)return;
        floatingBarBg=dialog.Selection;
        MonitorOverlay.StyleKey=floatingBarBg;
        SaveConfig("FloatingBarBg");
        QueueRedraw();
        NotifyControlStateChanged();
      }
    }

    static void AddPlacementMenu(ToolStripMenuItem parent) {
      var items = new Dictionary<string, ToolStripMenuItem>();
      foreach (var pair in new Dictionary<string,string> {
        { "left", Strings.FloatingLocLeft }, { "right", Strings.FloatingLocRight },
        { "bottomLeft", "左下角" }, { "bottomRight", "右下角" }
      }) {
        var item = new ToolStripMenuItem(pair.Value);
        item.Click += (s,e) => {
          ApplyOverlayCornerShared(pair.Key);
        };
        items.Add(pair.Key, item);
        parent.DropDownItems.Add(item);
      }
      var drag = new ToolStripMenuItem("拖动定位…") { ToolTipText = "拖动数据行，保存位置后恢复鼠标穿透。Esc 取消。" };
      drag.Click += (s,e) => MoveOverlay();
      parent.DropDownItems.Add(drag);
      parent.DropDownItems.Add(new ToolStripMenuItem("重置到主屏右上角", null, (s,e) => {
        ResetOverlayPositionShared();
      }));
      parent.DropDownItems.Add(new ToolStripSeparator());
      parent.DropDownItems.Add("自定义布局…", null, (s,e) => OpenPhaseTool("layout"));
      var styles = new ToolStripMenuItem("浮窗外观…") { ToolTipText = "已启用自定义布局时，取消勾选即可恢复这里的外观。" };
      styles.Click += (s,e) => ChooseOverlayStyle();
      parent.DropDownItems.Add(styles);
      parent.DropDownOpening += (s,e) => {
        foreach (var pair in items) pair.Value.Checked = pair.Key == floatingBarLoc;
        drag.Checked = OverlayPlacement.IsCustom(floatingBarLoc);
        styles.Text = "浮窗外观  ·  " + MonitorOverlay.StyleName(floatingBarBg) + "…";
      };
    }
  }

  internal static class CurveQuickMenu {
    internal static void Populate(ToolStripMenuItem menu, string slot, Func<CurveLibrary> read,
                                  Action<CurveLibrary,string> apply) {
      foreach (var item in menu.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
      try {
        var lib = read();
        string selected = lib.Binding(slot);
        foreach (var entry in lib.Entries.Where(c => !c.BuiltIn)) {
          string id = entry.Id;
          var choice = new ToolStripMenuItem(entry.Name.Replace("&","&&")) { Checked = selected == id };
          choice.Click += (s,e) => {
            try { apply(lib,id); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) {
              StudioDialog.Show(null, ex.Message, "切换曲线失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
          };
          menu.DropDownItems.Add(choice);
        }
        if (menu.DropDownItems.Count == 0)
          menu.DropDownItems.Add("请先在曲线库中复制一条曲线").Enabled = false;
      } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) {
        menu.DropDownItems.Add("曲线库读取失败").Enabled = false;
      }
    }
  }
}
