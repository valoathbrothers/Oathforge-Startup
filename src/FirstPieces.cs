using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace Oathforge
{
    // A fresh install has no known-good file yet. Let BepInEx create it and
    // finish the normal initial settings. Only the later piece rows may batch.
    internal sealed class FirstPieces
    {
        internal const string FileName="Raelaziel.OdinArchitect.cfg";
        internal const string Load="Loading [OdinArchitect 1.9.6] (Raelaziel.OdinArchitect)";
        private static readonly Guid ModuleId=new Guid("49f3e069-ed67-45b9-8071-b75eecd57515");
        private object first;
        private bool ready, stopped;
        private MethodInfo piece,bind;
        internal static bool Missing(string path)
        {
            try { File.GetAttributes(path);return false; }
            catch(FileNotFoundException){return true;}
            catch(Exception){return false;}
        }
        internal void Stop(){stopped=true;ready=false;}
        internal bool Observe(object file,string path)
        {
            if(stopped)return false;
            try
            {
                if(first==null)
                {
                    if(file==null || !Missing(path)){Stop();return false;}
                    first=file;
                    return false;
                }
                if(!ReferenceEquals(first,file)){Stop();return false;}
                if(ready)return true;
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0){Stop();return false;}
                using(var r=new StreamReader(path))
                {
                    if(r.ReadLine()!="## Settings file was created by plugin OdinArchitect v1.9.6" ||
                       r.ReadLine()!="## Plugin GUID: Raelaziel.OdinArchitect"){Stop();return false;}
                }
                ready=true;
                return true;
            }
            catch(Exception){Stop();return false;}
        }
        internal static bool Recognized(MethodInfo m)
        {
            if(m==null || m.Module.ModuleVersionId!=ModuleId || m.Module.Assembly.IsDynamic ||
               m.DeclaringType?.FullName!="OdinArchitect.PieceConfigMan" || !m.IsStatic)return false;
            string expected;
            if(m.Name=="Piece" && !m.IsGenericMethod)expected="EDBFE9224B913D7A4CF74724415FC5E8B6E18F9DEDD311D736B0B86D2CBE76BB";
            else if(m.Name=="Bind" && m.IsGenericMethodDefinition)expected="840CCC345588F5C508BE77278D1B63ACD4980EF651C3A2736B0785157773D952";
            else return false;
            var body=m.GetMethodBody()?.GetILAsByteArray();
            if(body==null)return false;
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(body)).Replace("-","")==expected;
        }
        internal bool Binder(MethodBase method)
        {
            if(stopped || !ready || !(method is MethodInfo m))return false;
            var def=m.IsGenericMethod?m.GetGenericMethodDefinition():m;
            if(def!=piece && def!=bind)
            {
                if(!Recognized(def))return false;
                if(def.Name=="Piece")piece=def;else bind=def;
            }
            if(StartupHelpers.Unmodified(def) && (def==m || StartupHelpers.Unmodified(m)))return true;
            Stop();
            return false;
        }
    }
}
