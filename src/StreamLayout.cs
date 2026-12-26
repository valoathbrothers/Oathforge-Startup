using System;
using System.IO;
using System.Net;
using System.Text;

namespace Oathforge
{
    // Only the bounded UnityFS directory is inspected. The original stream and
    // its ownership stay with Unity and the caller. No payload is read here.
    internal static class StreamLayout
    {
        internal enum Kind { Unknown, Lzma, Chunked }
        internal static Kind Inspect(Stream stream)
        {
            if(!stream.CanRead || !stream.CanSeek || stream.CanWrite || stream.Position!=0)return Kind.Unknown;
            return Inspect(stream,0,stream.Length);
        }
        // For a resource Unity will open at a file offset, all alignment and
        // end-of-directory seeks are relative to the resource, never the DLL.
        internal static Kind Inspect(Stream stream,long offset,long size)
        {
            if(!stream.CanRead || !stream.CanSeek || stream.CanWrite || size<32768 || offset<0 ||
                offset>stream.Length-size)return Kind.Unknown;
            long previous=stream.Position;
            try
            {
                if(previous!=offset)stream.Position=offset;
                using(var r=new BinaryReader(stream,Encoding.UTF8,true))
                {
                    if(Encoding.ASCII.GetString(r.ReadBytes(8))!="UnityFS\0")return Kind.Unknown;
                    int version=Read32(r);
                    if(version!=7 && version!=8)return Kind.Unknown;
                    SkipString(r); SkipString(r);
                    if(Read64(r)!=size)return Kind.Unknown;
                    int disk=Read32(r), plain=Read32(r), flags=Read32(r);
                    if(disk<=0 || disk>65536 || plain<30 || plain>65536 ||
                        (flags & ~0x283)!=0x40 || (flags&63)==1)return Kind.Unknown;
                    long relative=(flags&128)!=0 ? size-disk : Align(stream.Position-offset);
                    if(relative<stream.Position-offset || relative>size-disk)return Kind.Unknown;
                    stream.Position=offset+relative;
                    var data=r.ReadBytes(disk);
                    if(data.Length!=disk)return Kind.Unknown;
                    if((flags&63)!=0)data=Table(data,plain);
                    if(data.Length!=plain)return Kind.Unknown;
                    using(var blocks=new BinaryReader(new MemoryStream(data,false)))
                    {
                        blocks.BaseStream.Position=16;
                        int count=Read32(blocks);
                        if(count<1 || count>(plain-20)/10)return Kind.Unknown;
                        long bytes=disk;
                        bool lzma=false;
                        for(int i=0;i<count;i++){
                            int original=Read32(blocks), packed=Read32(blocks);
                            int codec=IPAddress.NetworkToHostOrder(blocks.ReadInt16())&63;
                            if(original<1 || packed<1 || codec>3 || (codec==1 && count!=1))return Kind.Unknown;
                            bytes+=packed;
                            if(bytes>size)return Kind.Unknown;
                            if(codec==1)lzma=true;
                        }
                        return lzma?Kind.Lzma:Kind.Chunked;
                    }
                }
            }
            catch(Exception){return Kind.Unknown;}
            finally{stream.Position=previous;}
        }
        internal static uint Buffer(Kind kind,long bytes)
        {
            if(kind!=Kind.Lzma || bytes<131072)return 0;
            return bytes>=8*1024*1024 ? 256u*1024u : 64u*1024u;
        }
    static int Read32(BinaryReader r) => IPAddress.NetworkToHostOrder(r.ReadInt32());
    static long Read64(BinaryReader r) => IPAddress.NetworkToHostOrder(r.ReadInt64());
    static long Align(long pos) => (pos+15)&~15L;
    static void Check(bool ok,string field)
    {
        if(!ok) throw new InvalidDataException("Unexpected "+field);
    }
    static void SkipString(BinaryReader r)
    {
        for(int i=0;i<256;i++) if(r.ReadByte()==0)return;
        throw new InvalidDataException("Header string");
    }

    static byte[] Table(byte[] input,int expected)
    {
        byte[] result=new byte[expected];
        int i=0, j=0;
        while(i<input.Length)
        {
            int token=input[i++], n=token>>4;
            if(n==15) { int extra; do { extra=input[i++]; n+=extra; } while(extra==255); }
            Check(j+n<=expected && i+n<=input.Length,"literal length");
            Array.Copy(input,i,result,j,n);
            i+=n; j+=n;
            if(i==input.Length)break;
            int offset=BitConverter.ToUInt16(input,i); i+=2;
            n=(token&15)+4;
            if(n==19) { int extra; do { extra=input[i++]; n+=extra; } while(extra==255); }
            Check(offset>0 && offset<=j && j+n<=expected,"match");
            while(n-->0){result[j]=result[j-offset]; ++j;}
        }
        Check(j==expected,"decoded metadata length");
        return result;
    }

    }
}
