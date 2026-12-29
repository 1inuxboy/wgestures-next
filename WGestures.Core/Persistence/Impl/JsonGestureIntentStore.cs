// WGestures Next — Modified 2026-12-29: Added whitelist SerializationBinder for safe JSON deserialization.
// Based on WGestures by YingDev (GNU GPL v2.0, see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using WGestures.Core.Commands;

//using Newtonsoft.Json;

namespace WGestures.Core.Persistence.Impl
{

    public class JsonGestureIntentStore : IGestureIntentStore
    {
        public string FileVersion { get; set; }
        public Dictionary<string, ExeApp> Apps { get; set; }
        public GlobalApp GlobalApp { get; set; }
        public AbstractCommand[] HotCornerCommands{get;set;} //4 corners + 4 edges

        private string jsonPath;
        private JsonSerializer ser = new JsonSerializer();

        private JsonGestureIntentStore() { }

        public JsonGestureIntentStore(string jsonPath, string fileVersion)
        {
            FileVersion = fileVersion;
            this.jsonPath = jsonPath;
            SetupSerializer();
            
            if (File.Exists(jsonPath))
            {
                Deserialize();
            }
            else
            {
                Apps = new Dictionary<string, ExeApp>();
                GlobalApp = new GlobalApp();
                HotCornerCommands = new AbstractCommand[8]; //4 corners + 4 edges
            }
        }

        public JsonGestureIntentStore(Stream stream, bool closeStream, string fileVersion)
        {
            FileVersion = fileVersion;
            SetupSerializer();
            Deserialize(stream, closeStream);
        }

        private void Deserialize(Stream stream, bool closeStream)
        {
            if(stream == null || !stream.CanRead) throw new ArgumentException("stream");
            try
            {
                using (var txtReader = new StreamReader(stream))
                using (var jsonReader = new JsonTextReader(txtReader))
                {
                    /*var ser = new JsonSerializer();
                    ser.Formatting = Formatting.None;
                    ser.TypeNameHandling = TypeNameHandling.Auto;

                    if (FileVersion.Equals("1"))
                    {
                        ser.Converters.Add(new GestureIntentConverter_V1());

                    }
                    else// if (FileVersion.Equals("2"))
                    {
                        ser.Converters.Add(new GestureIntentConverter());

                    }*/
                    var result = ser.Deserialize<SerializeWrapper>(jsonReader);
                    if (result == null || result.Global == null || result.Apps == null)
                    {
                        throw new InvalidDataException("Invalid gestures.wg2 content: missing required root objects.");
                    }

                    FileVersion = result.FileVersion;
                    GlobalApp = result.Global;
                    //Apps = result.Apps;

                    Apps = new Dictionary<string, ExeApp>();

                    //to lower
                    foreach(var a in result.Apps.Values)
                    {
                        a.ExecutablePath = a.ExecutablePath.ToLower();
                        Apps.Add(a.ExecutablePath, a);
                    }

                    //convert old version GestureButton Value ( 0->1, 1->2)
                    if(FileVersion == "1" || FileVersion == "2")
                    {
                        var globalIntents = GlobalApp.GestureIntents.Values.ToArray();
                        GlobalApp.GestureIntents.Clear();

                        foreach(var gestIntent in globalIntents)
                        {
                            gestIntent.Gesture.GestureButton += 1;
                            GlobalApp.GestureIntents.Add(gestIntent);
                        }

                        foreach(var app in Apps.Values)
                        {
                            var intents = app.GestureIntents.Values.ToArray();
                            app.GestureIntents.Clear();
                     
                            foreach (var gestIntent in intents)
                            {
                                gestIntent.Gesture.GestureButton += 1;
                                app.GestureIntents.Add(gestIntent);
                            }
                        }
                    }

                    HotCornerCommands = new AbstractCommand[8];
                    Array.Copy(result.HotCornerCommands, HotCornerCommands, result.HotCornerCommands.Length);
                    //HotCornerCommands = result.HotCornerCommands;
                }
            }
            finally
            {
                if (closeStream) stream.Dispose();
            }

            //todo: 完全在独立domain中加载json.net?
            /*var deserializeDomain = AppDomain.CreateDomain("jsonDeserialize");
            deserializeDomain.UnhandledException += (sender, args) => { throw new IOException(args.ExceptionObject.ToString()); };
            deserializeDomain.DomainUnload += (sender, args) =>
            {
                Console.WriteLine("deserializeDomain Unloaded");
            };
            var wrapperRef = (ISerializeWrapper)deserializeDomain.CreateInstanceAndUnwrap("SerializeWrapper", "SerializeWrapper.SerializeWrapper");

            wrapperRef.DeserializeFromStream(stream, FileVersion, closeStream);

            GlobalApp = wrapperRef.Global;
            Apps = wrapperRef.Apps;

            wrapperRef = null;

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
            GC.WaitForPendingFinalizers();

            AppDomain.Unload(deserializeDomain);
            deserializeDomain = null;

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
            GC.WaitForPendingFinalizers();*/
            
        }

        public JsonGestureIntentStore CreateDeepSnapshot()
        {
            using (var ms = new MemoryStream())
            {
                using (var sw = new StreamWriter(ms, new System.Text.UTF8Encoding(false), 4096, leaveOpen: true))
                using (var writer = new JsonTextWriter(sw))
                {
                    ser.Serialize(writer, new SerializeWrapper
                    {
                        Apps = Apps,
                        FileVersion = FileVersion,
                        Global = GlobalApp,
                        HotCornerCommands = HotCornerCommands
                    });
                }

                ms.Position = 0;
                return new JsonGestureIntentStore(ms, closeStream: false, fileVersion: FileVersion);
            }
        }

        public void SaveTo(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                throw new ArgumentException("targetPath");
            }

            using (var fs = new StreamWriter(targetPath))
            using (var writer = new JsonTextWriter(fs))
            {
                ser.Serialize(writer, new SerializeWrapper
                {
                    Apps = Apps,
                    FileVersion = FileVersion,
                    Global = GlobalApp,
                    HotCornerCommands = HotCornerCommands
                });
            }
        }

        private void Serialize()
        {
            using (var fs = new StreamWriter(jsonPath))
            {
                using (var writer = new JsonTextWriter(fs))
                {
                 
                    ser.Serialize(writer,new SerializeWrapper(){Apps = Apps, FileVersion = FileVersion, Global = GlobalApp, HotCornerCommands = HotCornerCommands});
                }
            }

            //todo: 完全在独立domain中加载json.net?
            /*var serializeDomain = AppDomain.CreateDomain("jsonDeserialize");
            serializeDomain.UnhandledException += (sender, args) => { throw new IOException(args.ExceptionObject.ToString()); };

            serializeDomain.DomainUnload += (sender, args) =>
            {
                Console.WriteLine("serializeDomain Unloaded");
            };
            var wrapperRef = (ISerializeWrapper)serializeDomain.CreateInstanceAndUnwrap("SerializeWrapper", "SerializeWrapper.SerializeWrapper");

            wrapperRef.FileVersion = FileVersion;
            wrapperRef.Apps = Apps;
            wrapperRef.Global = GlobalApp;
            wrapperRef.SerializeTo(jsonPath);

            wrapperRef = null;

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
            GC.WaitForPendingFinalizers();

            AppDomain.Unload(serializeDomain);
            serializeDomain = null;

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
            GC.WaitForPendingFinalizers();*/
        }

        private void Deserialize()
        {
            using (var file = new FileStream(jsonPath, FileMode.Open, FileAccess.Read))
            {
                Deserialize(file, false);
            }

        }

        private void SetupSerializer()
        {
            ser.Formatting = Formatting.None;
            ser.TypeNameHandling = TypeNameHandling.Auto;
            ser.SerializationBinder = WGesturesSerializationBinder.Instance;

            if (FileVersion.Equals("1"))
            {
                ser.Converters.Add(new GestureIntentConverter_V1());

            }else //if (FileVersion.Equals("2"))
            {
                ser.Converters.Add(new GestureIntentConverter());

            }
        }

        internal sealed class WGesturesSerializationBinder : ISerializationBinder
        {
            public static readonly WGesturesSerializationBinder Instance = new WGesturesSerializationBinder();

            private static readonly DefaultSerializationBinder DefaultBinder = new DefaultSerializationBinder();

            private static readonly HashSet<string> AllowedCoreTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                "WGestures.Core.Commands.AbstractCommand",
                "WGestures.Core.Commands.Impl.ChangeAudioVolumeCommand",
                "WGestures.Core.Commands.Impl.CmdCommand",
                "WGestures.Core.Commands.Impl.DoNothingCommand",
                "WGestures.Core.Commands.Impl.GotoUrlCommand",
                "WGestures.Core.Commands.Impl.HotKeyCommand",
                "WGestures.Core.Commands.Impl.OpenFileCommand",
                "WGestures.Core.Commands.Impl.PauseWGesturesCommand",
                "WGestures.Core.Commands.Impl.ScriptCommand",
                "WGestures.Core.Commands.Impl.SendTextCommand",
                "WGestures.Core.Commands.Impl.TaskSwitcherCommand",
                "WGestures.Core.Commands.Impl.WebSearchCommand",
                "WGestures.Core.Commands.Impl.WindowControlCommand",
                "WGestures.Core.AbstractApp",
                "WGestures.Core.ExeApp",
                "WGestures.Core.GlobalApp",
                "WGestures.Core.Gesture",
                "WGestures.Core.GestureIntent",
                "WGestures.Core.GestureIntentDict"
            };

            private static readonly HashSet<string> AllowedAppTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                "WGestures.App.Gui.Model.OrderableExeApp",
                "WGestures.App.Gui.Model.OrderableIntent"
            };

            public Type BindToType(string assemblyName, string typeName)
            {
                if (string.IsNullOrWhiteSpace(typeName) || typeName.IndexOf('[') >= 0 || typeName.IndexOf(']') >= 0)
                {
                    throw new JsonSerializationException("Disallowed or malformed type name in gestures file: " + (typeName ?? "<null>"));
                }

                var simpleAssembly = ExtractSimpleAssemblyName(assemblyName);
                var isAllowed =
                    (string.Equals(simpleAssembly, "WGestures.Core", StringComparison.OrdinalIgnoreCase) && AllowedCoreTypes.Contains(typeName)) ||
                    ((string.Equals(simpleAssembly, "WGestures", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(simpleAssembly, "WGestures.App", StringComparison.OrdinalIgnoreCase)) && AllowedAppTypes.Contains(typeName));

                if (!isAllowed)
                {
                    throw new JsonSerializationException(
                        string.Format("Disallowed type '{0}, {1}' in gestures file.", typeName, assemblyName ?? "<null>"));
                }

                return DefaultBinder.BindToType(assemblyName, typeName);
            }

            public void BindToName(Type serializedType, out string assemblyName, out string typeName)
            {
                DefaultBinder.BindToName(serializedType, out assemblyName, out typeName);
            }

            private static string ExtractSimpleAssemblyName(string assemblyName)
            {
                if (string.IsNullOrWhiteSpace(assemblyName)) return string.Empty;
                var commaIndex = assemblyName.IndexOf(',');
                return (commaIndex >= 0 ? assemblyName.Substring(0, commaIndex) : assemblyName).Trim();
            }
        }


        public bool TryGetExeApp(string key, out ExeApp found)
        {
            if (string.IsNullOrEmpty(key))
            {
                found = null;
                return false;
            }
            return Apps.TryGetValue(AppPathMatcher.NormalizePath(key), out found);
        }

        public bool TryMatchExeApp(string executablePath, out ExeApp found)
        {
            return AppPathMatcher.TryMatch(executablePath, Apps, out found);
        }

        public ExeApp GetExeApp(string key)
        {
            return Apps[key.ToLower()];
        }


        public void Remove(string key)
        {
            Apps.Remove(key.ToLower());
        }

        public void Remove(ExeApp app)
        {
            Remove(app.ExecutablePath.ToLower());
        }

        public void Add(ExeApp app)
        {
            app.ExecutablePath = app.ExecutablePath.ToLower();
            Apps.Add(app.ExecutablePath, app);
        }

        public void Save()
        {
            Serialize();

        }

        public JsonGestureIntentStore Clone()
        {
            //fixme: dummy impl
            var ret = new JsonGestureIntentStore();
            ret.GlobalApp = GlobalApp;
            ret.Apps = Apps;
            ret.FileVersion = FileVersion;
            ret.jsonPath = jsonPath;
            ret.HotCornerCommands = HotCornerCommands;
            return ret;
        }

        public void Import(JsonGestureIntentStore from, bool replace=false)
        {
            if (from == null) return;

            if (replace)
            {
                GlobalApp.GestureIntents.Clear();
                GlobalApp.IsGesturingEnabled = from.GlobalApp.IsGesturingEnabled;
                Apps.Clear();
                HotCornerCommands = from.HotCornerCommands;
            }else
            {
                for(var i=0; i<from.HotCornerCommands.Length; i++)
                {
                    if(from.HotCornerCommands[i] != null)
                    {
                        HotCornerCommands[i] = from.HotCornerCommands[i];
                    }
                }
            }
            
            GlobalApp.ImportGestures(from.GlobalApp);
            
            foreach (var kv in from.Apps)
            {
                ExeApp appInSelf;
                //如果应用程序已经在列表中，则合并手势
                if (TryGetExeApp(kv.Key.ToLower(), out appInSelf))
                {
                    appInSelf.ImportGestures(kv.Value);
                    appInSelf.IsGesturingEnabled = appInSelf.IsGesturingEnabled && kv.Value.IsGesturingEnabled;
                }
                else//否则将app添加到列表中
                {
                    Add(kv.Value);
                }
            }
        }

        public IEnumerator<ExeApp> GetEnumerator()
        {
            return Apps.Values.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        internal class SerializeWrapper
        {
            public string FileVersion { get; set; }
            public Dictionary<string, ExeApp> Apps { get; set; }
            public GlobalApp Global { get; set; }
            public AbstractCommand[] HotCornerCommands { get; set; } = new AbstractCommand[8];
        }

        internal class GestureIntentConverter : JsonConverter
        {
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                var dict = value as GestureIntentDict;
                serializer.Serialize(writer, dict.Values.ToList());
            }

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                var dict = new GestureIntentDict();
                var list = serializer.Deserialize<List<GestureIntent>>(reader);
                foreach (var i in list)
                {
                    dict.Add(i);
                }

                return dict;
            }

            public override bool CanConvert(Type objectType)
            {
                return objectType == typeof(GestureIntentDict);
            }
        }

        //.json
        internal class GestureIntentConverter_V1 : JsonConverter
        {
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                var dict = value as GestureIntentDict;
                serializer.Serialize(writer, dict.Values.ToList());
            }

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                var dict = new GestureIntentDict();
                var list = serializer.Deserialize<List<KeyValuePair<Gesture, GestureIntent>>>(reader);
                foreach (var i in list)
                {
                    Debug.WriteLine("Add Gesture: " + i.Value.Gesture);
                    dict.Add(i.Value);
                }

                return dict;
            }

            public override bool CanConvert(Type objectType)
            {
                return objectType == typeof(GestureIntentDict);
            }
        }
        /*
        public interface ISerializeWrapper
        {
             string FileVersion { get; set; }
             Dictionary<string, ExeApp> Apps { get; set; }
             GlobalApp Global { get; set; }

             void DeserilizeFromFile(string filename, string version);
            void DeserializeFromStream(Stream s, string version, bool close = false);
             void SerializeTo(string fileName);
        }*/
    }
}
