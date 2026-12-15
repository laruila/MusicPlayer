using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace LocalMusic
{
    public class AppConfig
    {
        public List<string> roots { get; set; }
        public string lastPath { get; set; }
        public double lastPosition { get; set; }
        public int volume { get; set; }
        public string loopMode { get; set; }
        public int winX { get; set; }
        public int winY { get; set; }
        public int winW { get; set; }
        public int winH { get; set; }
        public bool maximized { get; set; }

        public AppConfig()
        {
            roots = new List<string>();
            lastPath = "";
            lastPosition = 0;
            volume = 80;
            loopMode = "list";
            winX = int.MinValue;
            winY = int.MinValue;
            winW = 1240;
            winH = 800;
            maximized = false;
        }
    }

    public static class ConfigStore
    {
        public static string ExeDir
        {
            get { return Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location); }
        }

        public static string DataDir
        {
            get { return Path.Combine(ExeDir, "data"); }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(DataDir, "config.json"); }
        }

        public static string LogPath
        {
            get { return Path.Combine(DataDir, "app.log"); }
        }

        public static void EnsureDirs()
        {
            if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
        }

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string text = File.ReadAllText(ConfigPath, System.Text.Encoding.UTF8);
                    AppConfig cfg = new JavaScriptSerializer().Deserialize<AppConfig>(text);
                    if (cfg != null)
                    {
                        if (cfg.roots == null) cfg.roots = new List<string>();
                        if (cfg.winW < 300) cfg.winW = 1240;
                        if (cfg.winH < 200) cfg.winH = 800;
                        if (cfg.volume < 0 || cfg.volume > 100) cfg.volume = 80;
                        if (string.IsNullOrEmpty(cfg.loopMode)) cfg.loopMode = "list";
                        return cfg;
                    }
                }
            }
            catch (Exception ex) { Log(ex.ToString()); }
            return new AppConfig();
        }

        public static void Save(AppConfig cfg)
        {
            try
            {
                EnsureDirs();
                string json = new JavaScriptSerializer().Serialize(cfg);
                string tmp = ConfigPath + ".tmp";
                File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
                if (File.Exists(ConfigPath)) File.Delete(ConfigPath);
                File.Move(tmp, ConfigPath);
            }
            catch (Exception ex) { Log(ex.ToString()); }
        }

        public static void Log(string text)
        {
            try
            {
                EnsureDirs();
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + "\r\n", System.Text.Encoding.UTF8);
            }
            catch { }
        }
    }
}
