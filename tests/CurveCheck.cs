using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Collections.Generic;

class CurveCheck {
  const BindingFlags F=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
  static Type program;
  static void Set(string name,object value){program.GetField(name,F).SetValue(null,value);}
  static int Expected(int t,int[] x,int[] y) {
    if(t<=x[0])return y[0];
    for(int i=1;i<x.Length;i++){
      if(t<=x[i])return y[i-1]+(t-x[i-1])*(y[i]-y[i-1])/(x[i]-x[i-1]);
    }
    return y.Last();
  }
  static int Main(string[] args) {
    try {
      var a=Assembly.LoadFrom(args[0]);
      RuntimeHelpers.RunModuleConstructor(a.ManifestModule.ModuleHandle);
      program=a.GetType("OmenSuperHub.Program",true);
      var load=program.GetMethod("LoadFanConfig",F);
      var speed=program.GetMethod("GetFanSpeedForTemperature",F);
      foreach(var key in new[]{"monitorCPU","monitorGPU","cpuTempReady","gpuTempReady","tempReady"})Set(key,true);
      Set("autoFanProtect","off");
      foreach(var name in new[]{"silent","custom","cool"}) {
        var copy=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".txt");
        var raw=File.ReadAllText(copy);
        var points=File.ReadAllLines(copy).Where(line=>line.Contains("=")).ToDictionary(line=>line.Split('=')[0].Trim(),line=>line.Split('=')[1].Split(',').Select(t=>int.Parse(t.Trim())).ToArray());
        load.Invoke(null,new object[]{copy});
        if(File.ReadAllText(copy)!=raw)throw new Exception("curve modified "+name);
        int checks=0,err=0,prev=0;
        for(int cpu=20;cpu<=120;cpu++) {
          Set("smoothedCPUTemp",(float)cpu);
          int c=Expected(cpu,points["Fan_Table_CPU_Temperature_List"],points["Fan_Table_CPU_Fan_Speed_List"]);
          prev=0;
          for(int gpu=20;gpu<=120;gpu++) {
            Set("smoothedGPUTemp",(float)gpu);
            int g=Expected(gpu,points["Fan_Table_GPU_Temperature_List"],points["Fan_Table_GPU_Fan_Speed_List"]);
            int actual=(int)speed.Invoke(null,null);
            int delta=Math.Abs(actual-Math.Max(c,g));
            if(delta>1 || actual<prev)throw new Exception("invalid curve "+name+" "+cpu+"/"+gpu+" actual "+actual+" delta "+delta);
            prev=actual;
            err=Math.Max(err,delta);checks++;
          }
        }
        Console.WriteLine("PASS "+name+" CPU/GPU pairs="+checks+" max deviation="+err+" RPM");
      }
      return 0;
    } catch(Exception ex){Console.WriteLine(ex);return 1;}
  }
}
