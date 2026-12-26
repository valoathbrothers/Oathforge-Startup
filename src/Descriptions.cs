using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection.Emit;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;

namespace Oathforge
{
    // Keep the loader's own save, converter, current value, grouping and write order.
    // Only the static comment printed immediately above an entry can be reused.
    internal sealed class Descriptions
    {
        private sealed class Row
        {
            internal string Text, Ending;
            internal NumberFormatInfo Format;
            internal Func<object,Type,string> Converter;
        }
        private readonly Dictionary<ConfigEntryBase,Row> rows = new Dictionary<ConfigEntryBase,Row>();
        private ConfigFile file;
        // One plugin may alternate between several settings files. Rows are
        // keyed by the exact entry, never by a setting name or file name.
        private readonly Dictionary<ConfigFile,int> counts = new Dictionary<ConfigFile,int>();
        private int fileRows;
        private readonly ConfigFile only;
        private readonly bool ranges;
        internal Descriptions(ConfigFile only=null,bool ranges=false){this.only=only;this.ranges=ranges;}
        private int chars;
        internal int Hits, NewRows, Bypassed, Direct, Buffered;
        private bool finalWrite;
        [ThreadStatic] internal static Descriptions Active;
        private static readonly UTF8Encoding Encoding = new UTF8Encoding(false, true);
        internal static bool Matched;
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> code)
        {
            var body=new List<CodeInstruction>(code);
            var method=typeof(ConfigEntryBase).GetMethod(nameof(ConfigEntryBase.WriteDescription),new[]{typeof(StreamWriter)});
            var calls=body.FindAll(x=>(x.opcode==OpCodes.Callvirt || x.opcode==OpCodes.Call) && Equals(x.operand,method));
            Matched=calls.Count==1;
            if(Matched)
            {
                calls[0].opcode=OpCodes.Call;
                calls[0].operand=AccessTools.Method(typeof(Descriptions),nameof(Write));
                var ctor=typeof(StreamWriter).GetConstructor(new[]{typeof(string),typeof(bool),typeof(Encoding)});
                var writers=body.FindAll(x=>x.opcode==OpCodes.Newobj && Equals(x.operand,ctor));
                if(writers.Count==1 && !(Harmony.GetPatchInfo(ctor)?.Owners.Count>0))
                {
                    writers[0].opcode=OpCodes.Call;
                    writers[0].operand=AccessTools.DeclaredMethod(typeof(Descriptions),nameof(OpenWriter));
                }
            }
            return body;
        }

        // Only repeated larger settings files. Keep each open, serialization,
        // flush, exception and close in its original synchronous Save call.
        internal static StreamWriter OpenWriter(string path,bool append,Encoding encoding)
        {
            var cache=Active;
            if(cache!=null && !append && cache.only==null && cache.fileRows>=16 &&
               cache.file!=null && string.Equals(path,cache.file.ConfigFilePath,StringComparison.Ordinal) &&
               encoding!=null && encoding.GetType()==typeof(UTF8Encoding))
            {
                ++cache.Buffered;
                return new StreamWriter(path,false,encoding,4096);
            }
            return new StreamWriter(path,append,encoding);
        }

        internal void Clear()
        {
            rows.Clear();
            counts.Clear();
            fileRows=0;
            file=null;
            chars=0;
        }

        // On a grouped flush, the next plugin normally clears this cache.
        // Reuse existing comments but do not build buffers for one-off writes.
        internal void Flush(Action write)
        {
            bool prior=finalWrite;
            finalWrite=true;
            try { write(); }
            finally { finalWrite=prior; }
        }

        // A custom acceptable-values object or converter can produce dynamic text.
        // Always delegate those calls, including when a converter has been replaced.
        internal static void Write(ConfigEntryBase entry, StreamWriter writer)
        {
            var cache=Active;
            if(cache==null || entry==null || writer==null || writer.GetType()!=typeof(StreamWriter) ||
                (cache.only!=null && !ReferenceEquals(cache.only,entry.ConfigFile)))
            { entry.WriteDescription(writer); return; }
            string text;
            try { text=cache.Render(entry,writer.NewLine); }
            catch(Exception) { cache.Clear(); Active=null; text=null; }
            if(text==null){ cache.Bypassed++; entry.WriteDescription(writer); }
            else writer.Write(text);
        }

        private string Render(ConfigEntryBase entry,string ending)
        {
            if(finalWrite && !rows.ContainsKey(entry))
            {
                ++Direct;
                return null;
            }
            if(!ReferenceEquals(file,entry.ConfigFile))
            {
                if(file!=null)counts[file]=fileRows;
                if(counts.Count>=4 && !counts.ContainsKey(entry.ConfigFile))Clear();
                file=entry.ConfigFile;
                counts.TryGetValue(file,out fileRows);
            }
            if(!entry.GetType().IsGenericType ||
               entry.GetType().GetGenericTypeDefinition()!=typeof(ConfigEntry<>)) return null;
            var type=entry.SettingType;
            // Only BepInEx's exact, immutable numeric ranges. Its standard
            // description uses String.Format and therefore the active culture.
            var range=entry.Description.AcceptableValues;
            if(range!=null && (!ranges || !(
                (type==typeof(int) && range.GetType()==typeof(AcceptableValueRange<int>)) ||
                (type==typeof(float) && range.GetType()==typeof(AcceptableValueRange<float>)))))return null;
            bool integer=type==typeof(int) || type==typeof(uint) || type==typeof(long) || type==typeof(ulong) ||
                         type==typeof(short) || type==typeof(ushort) || type==typeof(byte) || type==typeof(sbyte);
            if(!type.IsEnum && type!=typeof(string) && type!=typeof(bool) &&
               !integer && type!=typeof(float) && type!=typeof(double)) return null;
            var converter=TomlTypeConverter.GetConverter(type)?.ConvertToString;
            if(converter==null) return null;
            var format=range!=null || integer ? NumberFormatInfo.CurrentInfo : NumberFormatInfo.InvariantInfo;
            if(!format.IsReadOnly || (range!=null && CultureInfo.CurrentCulture.GetType()!=typeof(CultureInfo))) return null;
            if(rows.TryGetValue(entry,out var old))
            {
                if(old.Format!=format || old.Ending!=ending || !ReferenceEquals(old.Converter,converter)) return null;
                Hits++;
                return old.Text;
            }
            if(rows.Count>=4096 || chars>=1024*1024 || converter.Method.Module!=typeof(ConfigFile).Module ||
                converter.GetInvocationList().Length!=1 ||
                entry.Description.Description?.Length>4096 || (entry.DefaultValue as string)?.Length>4096) return null;
            string value;
            using(var bytes=new MemoryStream(512))
            using(var capture=new StreamWriter(bytes,Encoding,256))
            {
                capture.NewLine=ending;
                entry.WriteDescription(capture);
                capture.Flush();
                value=Encoding.GetString(bytes.GetBuffer(),0,(int)bytes.Length);
            }
            if(value.Length>8192)return value;
            rows.Add(entry,new Row { Text=value, Format=format, Converter=converter, Ending=ending });
            chars+=value.Length;
            fileRows++;
            NewRows++;
            return value;
        }
    }
}
