// Read embedded generation metadata from supported media containers. Recovered information helps identify
// the original workflow for older results.

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace AIControlPanel.Services;

// Read ComfyUI's PNG tEXt and MP4 mdta prompt without decoding media or running the embedded graph.
internal static class GalleryMetadata
{
    private const int Limit=4*1024*1024;
    // Read and parse metadata from a file, supporting PNG and JSON formats.
    internal static JsonObject? Read(string path)
    {
        using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        using var reader=new BinaryReader(file);
        if(file.Length<16) return null;
        if(Path.GetExtension(path).Equals(".png",StringComparison.OrdinalIgnoreCase))
        {
            if(!CheckPng(file)) return null;
            while(file.Position+12<=file.Length && file.Position<Limit)
            {
                var size=U32(reader);
                var tag=reader.ReadBytes(4);
                if(tag.AsSpan().SequenceEqual("IDAT"u8) || size>Limit || size>file.Length-file.Position-4) break;
                if(tag.AsSpan().SequenceEqual("tEXt"u8) && size>7)
                {
                    var bytes=reader.ReadBytes((int)size);
                    if(bytes.AsSpan(0,7).SequenceEqual("prompt\0"u8))
                        return JsonNode.Parse(bytes.AsSpan(7)) as JsonObject;
                }
                else file.Position+=size;
                file.Position+=4;
            }
        }
        else if(Path.GetExtension(path).Equals(".mp4",StringComparison.OrdinalIgnoreCase))
        {
            var end=file.Length;
            foreach(var tag in new[]{"moov","udta","meta"})
                if(!Find(reader,end,Code(tag),out end)) return null;
            file.Position+=4;
            var start=file.Position;
            if(!Find(reader,end,Code("keys"),out var keyEnd) || keyEnd-file.Position<8) return null;
            file.Position+=4;
            var count=U32(reader);
            for(uint i=1;i<=count && i<=1024 && file.Position+8<=keyEnd;i++)
            {
                var size=U32(reader);
                var space=U32(reader);
                if(size<8 || size-8>keyEnd-file.Position) break;
                var pos=file.Position;
                if(size==14 && space==Code("mdta") && reader.ReadBytes(6).AsSpan().SequenceEqual("prompt"u8))
                {
                    file.Position=start;
                    if(!Find(reader,end,Code("ilst"),out end) || !Find(reader,end,i,out end) ||
                       !Find(reader,end,Code("data"),out end)) return null;
                    file.Position+=8;
                    var length=end-file.Position;
                    if(length is >0 and <=Limit) return JsonNode.Parse(reader.ReadBytes((int)length)) as JsonObject;
                    return null;
                }
                file.Position=pos+size-8;
            }
        }
        return null;
    }

    // Verify PNG file header by reading first 8 bytes from stream.
    private static bool CheckPng(Stream file)
    {
        file.Position=0;
        Span<byte> header=stackalloc byte[8];
        file.ReadExactly(header);
        return header.SequenceEqual(new byte[]{137,80,78,71,13,10,26,10});
    }
    private static uint U32(BinaryReader r)=>BinaryPrimitives.ReverseEndianness(r.ReadUInt32());
    private static uint Code(string tag)=>BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(tag));
    // Search for a specific box in a binary file within a limited range.
    private static bool Find(BinaryReader r,long end,uint key,out long boxEnd)
    {
        var stream=r.BaseStream;
        boxEnd=0;
        for(var i=0;i<4096 && stream.Position+8<=end;i++)
        {
            var start=stream.Position;
            long length=U32(r);
            var type=U32(r);
            if(length==1) length=BinaryPrimitives.ReverseEndianness(r.ReadInt64());
            if(length<stream.Position-start || length>end-start) return false;
            boxEnd=start+length;
            if(type==key) return true;
            stream.Position=boxEnd;
        }
        return false;
    }
}
