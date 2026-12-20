using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace OmenSuperHub {
  // No writes on startup. A missing file selects the original renderer and no global keys.
  internal sealed class PhaseOptions {
    internal const string FileName = "PhaseOne.json";
    public int Version { get; set; } = 1;
    public bool ShowPreset { get; set; } = true;
    public string Theme { get; set; } = "system";
    public HotkeySettings Hotkeys { get; set; } = new HotkeySettings();
    public Dictionary<string,OverlayLayout> Layouts { get; set; } = new Dictionary<string,OverlayLayout> {
      { "global",new OverlayLayout() }
    };
    static readonly JsonSerializerSettings Serializer = new JsonSerializerSettings {
      ObjectCreationHandling=ObjectCreationHandling.Replace, MaxDepth=10,
      MissingMemberHandling=MissingMemberHandling.Error, TypeNameHandling=TypeNameHandling.None
    };

    internal OverlayLayout For(string preset) {
      if (preset != null && Layouts.TryGetValue(preset,out var custom)) return custom;
      return Layouts["global"];
    }

    internal PhaseOptions Copy() => Parse(JsonConvert.SerializeObject(this));
    internal static void ValidateFile(string json) { Parse(json); }
    internal static PhaseOptions Parse(string json) {
      if (string.IsNullOrWhiteSpace(json) || json.Length>65536) throw new InvalidDataException("配置为空或超出 64 KiB。");
      PhaseOptions value;
      try { value=JsonConvert.DeserializeObject<PhaseOptions>(json,Serializer); }
      catch(JsonException ex) { throw new InvalidDataException("浮窗与快捷键配置格式无效。",ex); }
      if(value==null || value.Version!=1 || value.Layouts==null || !value.Layouts.ContainsKey("global") ||
         value.Hotkeys==null || value.Hotkeys.Bindings==null)
        throw new InvalidDataException("浮窗与快捷键配置不完整或版本不兼容。");
      if(value.Theme==null)value.Theme="system";
      if(value.Theme!="system" && value.Theme!="dark" && value.Theme!="light")
        throw new InvalidDataException("界面主题设置无效。");
      PhaseHotkeys.Validate(value.Hotkeys);
      foreach(var pair in value.Layouts) {
        if((pair.Key!="global" && !CurveLibrary.Slots.Contains(pair.Key)) || pair.Value==null)
          throw new InvalidDataException("预设布局无效。");
        pair.Value.Validate();
      }
      return value;
    }
  }

  internal sealed class PhaseSettingsStore {
    readonly string path;
    readonly bool preview;
    string original;
    internal PhaseOptions Value { get; private set; } = new PhaseOptions();
    internal string Error { get; private set; }
    internal PhaseSettingsStore(string directory,bool preview) {
      path=Path.Combine(directory,PhaseOptions.FileName);
      this.preview=preview;
      try {
        original=Read();
        if(original!=null)Value=PhaseOptions.Parse(original);
      } catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException) {
        Error=ex.Message;
      }
    }
    string Read() {
      try {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 || new FileInfo(path).Length>65536)
          throw new InvalidDataException("配置文件过大或为链接。");
        return File.ReadAllText(path,Encoding.UTF8);
      } catch(FileNotFoundException) {return null;}
    }
    internal string Save(PhaseOptions change) {
      try {
        string json=JsonConvert.SerializeObject(change,Formatting.Indented);
        var next=PhaseOptions.Parse(json);
        if(!preview) {
          if(Error!=null)return Error+" 请先恢复备份。";
          if(Encoding.UTF8.GetByteCount(json)>65536) return "配置超过 64 KiB。";
          if(original!=Read())return "设置已由其他程序更改，请重启 OSH 后再试。";
          MonitorStorage.WriteTextAtomic(path,json);
          original=json;
        }
        Value=next;
        return null;
      } catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is JsonException) {
        return ex.Message;
      }
    }
  }
}
