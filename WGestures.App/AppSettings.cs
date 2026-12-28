using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Text;
using System.IO;
using System.Windows.Forms;
using WGestures.Common.Product;

namespace WGestures.App
{
    internal static class AppSettings
    {
        public static string CheckForUpdateUrl
        {
            get
            {

#if DEBUG
                return ConfigurationManager.AppSettings.Get(Constants.CheckForUpdateUrlAppSettingKey);// "http://localhost:1226/projects/latestVersion?product=WGestures";

#else
                return ConfigurationManager.AppSettings.Get(Constants.CheckForUpdateUrlAppSettingKey);

#endif
            }
        }

        public static string ProductHomePage
        {
            get { return ConfigurationManager.AppSettings.Get(Constants.ProductHomePageAppSettingKey); }
        }

        public static string UserDataDirectory
        {
            get
            {
                var baseDir = !string.IsNullOrEmpty(Application.StartupPath)
                    ? Application.StartupPath
                    : AppDomain.CurrentDomain.BaseDirectory;
                var userDataDir = Path.Combine(baseDir, "user-data");
                if (!Directory.Exists(userDataDir))
                    Directory.CreateDirectory(userDataDir);
                return userDataDir;
            }
        }



        public static string ConfigFilePath
        {
            get { return Path.Combine(UserDataDirectory, "config.plist"); }
        }

        public static string GesturesFilePath
        {
            get { return Path.Combine(UserDataDirectory, "gestures.wg2"); }
        }

        public static string DefaultGesturesFilePath
        {
            get
            {
                var baseDir = !string.IsNullOrEmpty(Application.StartupPath)
                    ? Application.StartupPath
                    : AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(baseDir, "defaults", "gestures.wg2");
            }
        }


        public static string ConfigFileVersion
        {
            get { return "1"; }
        }

        public static string GesturesFileVersion
        {
            get { return "3"; }
        }
        
    }
}
