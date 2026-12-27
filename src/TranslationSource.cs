using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
namespace Oathforge
{
    // Only the launched game's read-only text inputs consumed by Localization.LoadCSV.
    // Each entry refers weakly to a string already retained by the row parser.
    // No byte arrays or pointer views leave this call. Reloads, new objects,
    // changed contents and new hooks require the original decoder.
    internal sealed class TranslationSource
    {
        private sealed class Hit
        {
            internal WeakReference<TextAsset> owner;
            internal WeakReference<string> value;
            internal int size;
            internal Hash128 stamp;
        }
        private readonly Dictionary<int,Hit> prior=new Dictionary<int,Hit>();
        private readonly MethodInfo[] inputs;
        private int hits,changes,reads,failures;
        private long avoided;
        private bool stopped;
        internal string Summary=>" textHits="+hits+" textLoads="+reads+" textChanges="+changes+" textErrors="+failures+
            " textBytes="+avoided;
        private static bool Free(MethodInfo m)=>StartupHelpers.Unmodified(m);
        private TranslationSource(MethodInfo[] dependencies){inputs=dependencies;}
        internal static TranslationSource Create()
        {
            try
            {
                var t=typeof(TextAsset);
                if(t.Module.ModuleVersionId!=new Guid("f3cbccc0-a7a6-4989-ab38-1135c726b330"))return null;
                var list=t.GetMethods(BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly)
                    .Where(m=>m.Name=="get_text" || m.Name=="get_bytes" || m.Name=="GetData" || m.Name=="DecodeString" ||
                           m.Name=="get_dataSize" || m.Name.StartsWith("GetDataPtr",StringComparison.Ordinal) ||
                           m.Name.StartsWith("GetDataSize",StringComparison.Ordinal) || m.Name.StartsWith("get_bytes_",StringComparison.Ordinal))
                    .ToList();
                var size=new[]{new {name="get_text",bytes=30},new {name="get_bytes",bytes=22},new {name="GetData",bytes=93},
                    new {name="DecodeString",bytes=207},new {name="get_dataSize",bytes=7}};
                foreach(var api in size)if(list.Single(m=>m.Name==api.name).GetMethodBody()?.GetILAsByteArray().Length!=api.bytes)return null;
                list.AddRange(typeof(Hash128).GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)
                    .Where(m=>m.Name.StartsWith("Compute",StringComparison.Ordinal)));
                list.Add(typeof(UnityEngine.Object).GetMethod("GetInstanceID",Type.EmptyTypes));
                return list.All(Free) ? new TranslationSource(list.ToArray()) : null;
            }
            catch(Exception){return null;}
        }
        internal void End(){stopped=true; prior.Clear();}
        internal string Read(TextAsset input)
        {
            // Errors from Unity's original decoder must propagate unchanged.
            bool normal=false;
            string decoded=null;
            try
            {
                if(stopped || input==null)goto original;
                if(!inputs.All(Free)){End();goto original;}
                int id=input.GetInstanceID();
                long size=input.dataSize;
                if(id==0 || size<=0 || size>24*1024*1024)goto original;
                var bytes=input.GetData<byte>();
                if(!bytes.IsCreated || bytes.Length!=size)goto original;
                var stamp=Hash128.Compute(bytes);
                if(prior.TryGetValue(id,out var item))
                {
                    if(item.size==size && item.stamp==stamp && item.owner.TryGetTarget(out var owner) &&
                       ReferenceEquals(owner,input) && item.value.TryGetTarget(out var value))
                    {
                        ++hits;
                        avoided+=size;
                        return value;
                    }
                    prior.Remove(id);
                    ++changes;
                }
                if(prior.Count>=32)goto original;
                normal=true;
                string text=decoded=input.text;
                normal=false;
                ++reads;
                if(text!=null && text.Length<=6*1024*1024 && !stopped)
                    prior[id]=new Hit{owner=new WeakReference<TextAsset>(input),value=new WeakReference<string>(text),
                        size=(int)size,stamp=stamp};
                return text;
            }
            catch(Exception) when(!normal)
            {
                ++failures;
                End();
                if(decoded!=null)return decoded;
            }
        original:
            return input.text;
        }
    }
}
