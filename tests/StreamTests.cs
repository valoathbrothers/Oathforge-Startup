using System;
using System.IO;
using System.Text;
using System.Net;
using Oathforge;
class CheckLayout
{
    static int passed;
    static void Check(bool test){if(!test)throw new Exception("Case "+passed);passed++;}
    // Synthetic UnityFS-like tables, no assets. Track seeks so that any attempt to read
    // data after the directory fails the test.
    sealed class Track: MemoryStream {
        internal bool over;
        internal Track(byte[] data):base(data,false){}
        public override int Read(byte[] b,int i,int n){if(Position+n>128)over=true;return base.Read(b,i,n);}
        public override int ReadByte(){if(Position>=128)over=true;return base.ReadByte();}
    }
    static byte[] Fixture(int codec,bool lz4,bool corrupt)
    {
        var data=new byte[160*1024];
        var table=new byte[34];
        using(var w=new BinaryWriter(new MemoryStream(table))){
            w.BaseStream.Position=16;
            w.Write(IPAddress.HostToNetworkOrder(1));
            w.Write(IPAddress.HostToNetworkOrder(204800));
            w.Write(IPAddress.HostToNetworkOrder(corrupt?300000:160000));
            w.Write(IPAddress.HostToNetworkOrder((short)codec));
        }
        using(var w=new BinaryWriter(new MemoryStream(data))){
            w.Write(Encoding.ASCII.GetBytes("UnityFS\0"));
            w.Write(IPAddress.HostToNetworkOrder(8));
            w.Write(new byte[]{0,0});
            w.Write(IPAddress.HostToNetworkOrder((long)data.Length));
            w.Write(IPAddress.HostToNetworkOrder(lz4?36:34));
            w.Write(IPAddress.HostToNetworkOrder(34));
            w.Write(IPAddress.HostToNetworkOrder(lz4?0x243:0x40));
            w.BaseStream.Position=48;
            if(lz4)w.Write(new byte[]{240,19});
            w.Write(table);
        }
        return data;
    }
    static void Main()
    {
        foreach(bool packed in new[]{true,false})
            foreach(int id in new[]{0,1,2,3,17})
                foreach(bool damaged in new[]{false,true}){
                    using(var stream=new Track(Fixture(id,packed,damaged))){
                        var expected=damaged||id>3?StreamLayout.Kind.Unknown:id==1?StreamLayout.Kind.Lzma:StreamLayout.Kind.Chunked;
                        Check(StreamLayout.Inspect(stream)==expected);
                        Check(stream.Position==0 && !stream.over);
                        stream.Position=1;
                        Check(StreamLayout.Inspect(stream)==StreamLayout.Kind.Unknown && stream.Position==1);
                    }
                }
        Check(StreamLayout.Buffer(StreamLayout.Kind.Chunked,1<<26)==0);
        Check(StreamLayout.Buffer(StreamLayout.Kind.Lzma,1<<26)==262144);
        Check(StreamLayout.Buffer(StreamLayout.Kind.Lzma,1<<20)==65536);
        Check(StreamLayout.Buffer(StreamLayout.Kind.Unknown,1<<20)==0);
        foreach(bool packed in new[]{true,false})
        foreach(int pad in new[]{1,16,17,25})
        {
            var resource=Fixture(1,packed,false);
            var file=new byte[resource.Length+pad+5];
            Array.Copy(resource,0,file,pad,resource.Length);
            using(var stream=new MemoryStream(file,false))
            {
                stream.Position=2;
                Check(StreamLayout.Inspect(stream,pad,resource.Length)==StreamLayout.Kind.Lzma);
                Check(StreamLayout.Inspect(stream,pad,resource.Length+1)==StreamLayout.Kind.Unknown);
                Check(StreamLayout.Inspect(stream,pad-1,resource.Length)==StreamLayout.Kind.Unknown);
                Check(StreamLayout.Inspect(stream,long.MaxValue,resource.Length)==StreamLayout.Kind.Unknown);
                Check(stream.Position==2);
            }
        }
        var random=new Random(103);
        for(int i=0;i<1000;i++){
            var b=Fixture(1,true,false);
            b[random.Next(84)]=(byte)random.Next(256);
            using(var stream=new Track(b)){
                StreamLayout.Inspect(stream);
                Check(stream.Position==0 && stream.CanRead);
            }
        }
        Console.WriteLine("Stream checks passed "+passed);
    }
}
