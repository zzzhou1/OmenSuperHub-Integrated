using System;
using System.Collections.Generic;
using System.IO;
using OmenSuperHub;

// Compile with src/PhaseHotkeys.cs and src/StudioUi.cs.
// The fake never calls a native registration function.
static class PhaseHotkeyChecks {
  static void Check(bool condition, string reason) {
    if (!condition) throw new Exception(reason);
  }

  [STAThread]
  public static void Main() {
    var held = new HashSet<int>();
    int registrations = 0;
    string last = null;
    var service = new PhaseHotkeys(cmd => last = cmd, (id, mods, key) => {
      registrations++;
      Check((mods & 0x4000) != 0, "MOD_NOREPEAT missing");
      if (key == 'Z') return 1409;
      Check(held.Add(id), "Duplicate native registration");
      return 0;
    }, id => Check(held.Remove(id), "Unknown registration"));
    var settings = new HotkeySettings();
    string error;
    Check(service.TryApply(settings, out error) && registrations == 0, "Off by default");
    settings.Enabled = true;
    Check(service.TryApply(settings, out error) && held.Count == 8, "Initial registration");
    for (int i = 1; i <= 5; i++) {
      service.Dispatch(0x300 + '0' + i);
      Check(last == "PresetCustom" + i, "Direct preset");
    }
    service.Dispatch(0x300 + 'N');
    Check(last == "next", "Cycle");
    settings.Bindings["next"] = "Ctrl+Alt+H";
    settings.Bindings["history"] = "Ctrl+Alt+N";
    Check(service.TryApply(settings, out error) && registrations == 8, "Reuse on swap");
    service.Dispatch(0x300 + 'N');
    Check(last == "history", "Updated routing");

    settings.Bindings["next"] = "Ctrl+Alt+N";
    Check(!service.TryApply(settings, out error) && registrations == 8, "Block duplicate combinations");
    settings.Bindings["next"] = "Ctrl+Shift+F11";
    settings.Bindings["history"] = "Alt+Z";
    bool saved = false;
    Check(!service.TryApplyAndSave(settings, () => { saved = true; return null; }, out error) &&
      error.Contains("Alt+Z") && !saved && held.Count == 8, "Conflict rollback");
    service.Dispatch(0x300 + 'H');
    Check(last == "next", "Original bindings remain live");
    settings.Bindings["history"] = "";
    Check(!service.TryApplyAndSave(settings, () => "write failed", out error) &&
      error == "write failed" && held.Count == 8, "Failed persistence rollback");
    Check(service.TryApplyAndSave(settings, () => null, out error) && held.Count == 7, "Per-action off");
    service.Dispatch(0x300 + 'O');
    service.Dispatch(0x300 + 'N');
    Check(last == "toggle", "Stale messages ignored");
    settings.Enabled = false;
    Check(service.TryApply(settings, out error) && held.Count == 0, "Release all");
    settings.Enabled = true;
    Check(service.TryApply(settings, out error), "Re-enable");
    service.Dispose();
    service.Dispose();
    Check(held.Count == 0 && !service.TryApply(settings, out error), "Idempotent disposal");

    foreach (string invalid in new[] { null, "A", "Ctrl+F12", "Ctrl+Alt", "Ctrl+Ctrl+X", "Ctrl+!" }) {
      settings.Bindings["next"] = invalid;
      try {
        PhaseHotkeys.Validate(settings);
        throw new Exception("Unexpected combination accepted: " + invalid);
      } catch (InvalidDataException) { }
    }
    Console.WriteLine("Phase hotkeys PASS (mock registrations only)");
  }
}
