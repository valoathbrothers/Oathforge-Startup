using System.IO;
using UnityEngine;

namespace Oathforge
{
    /// <summary>
    /// Optional early native request for cooperating startup plugins on the loading thread.
    /// The caller owns the stream and the request. Keep the stream alive until bundle unload.
    /// Do independent work before awaiting completion. Do not submit a second load.
    /// A null return means that no request was made. Unity exceptions propagate normally.
    /// </summary>
    public static class StartupStreams
    {
        public static AssetBundleCreateRequest Begin(Stream original)
        {
            if(!BundleReads.CanRequest || original==null || !original.CanRead ||
               !original.CanSeek || original.CanWrite || original.Position!=0)return null;
            return AssetBundle.LoadFromStreamAsync(original);
        }
    }
}
