using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ChapGiti.Domain.Printing;

public static class PrivateDocumentFormat
{
    public const int MaxBytes = 100 * 1024 * 1024;
    public const int MultipartLimit = 3 * MaxBytes + 1024 * 1024;
    public static readonly IReadOnlyDictionary<string,string> Types = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"]="application/pdf", [".doc"]="application/msword",
        [".docx"]="application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".zip"]="application/zip", [".psd"]="image/vnd.adobe.photoshop",
        [".png"]="image/png", [".jpg"]="image/jpeg", [".jpeg"]="image/jpeg", [".webp"]="image/webp"
    };

    public static bool MatchesDeclaration(string extension, string? declaration)
    {
        var type = declaration?.Split(';')[0].Trim().ToLowerInvariant();
        return Types.TryGetValue(extension, out var expected) && (type == expected ||
            type is null or "" or "application/octet-stream" ||
            extension is ".zip" or ".docx" && type is "application/zip" or "application/x-zip-compressed" ||
            extension == ".jpg" && type == "image/jpg" ||
            extension == ".psd" && type is "application/photoshop" or "image/x-photoshop" or "application/x-photoshop");
    }

    public static bool IsValid(byte[] file,string extension)
    {
        if (file.Length is 0 or > MaxBytes) return false;
        return extension switch
        {
            ".doc" => IsWordCompound(file),
            ".docx" or ".zip" => ValidArchive(file,extension == ".docx"),
            ".psd" => IsPhotoshop(file),
            _ => Tickets.TicketFileFormat.Mime(file,extension) != null
        };
    }

    private static bool IsPhotoshop(ReadOnlySpan<byte> data)
    {
        if(data.Length < 40 || !data.StartsWith("8BPS"u8) || BinaryPrimitives.ReadUInt16BigEndian(data[4..]) != 1 ||
           data.Slice(6,6).IndexOfAnyExcept((byte)0) >= 0) return false;
        int channels=BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
        uint height=BinaryPrimitives.ReadUInt32BigEndian(data[14..]), width=BinaryPrimitives.ReadUInt32BigEndian(data[18..]);
        var depth=BinaryPrimitives.ReadUInt16BigEndian(data[22..]);
        if(channels is <1 or >56 || width is 0 or >30000 || height is 0 or >30000 ||
            depth is not (1 or 8 or 16 or 32) || BinaryPrimitives.ReadUInt16BigEndian(data[24..])>9) return false;
        int offset=26;
        for(var section=0;section<3;section++)
        {
            if(offset>data.Length-4) return false;
            uint size=BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if(size>data.Length-offset-4) return false;
            offset+=4+(int)size;
        }
        if(offset>=data.Length-2) return false;
        int compression=BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
        return compression switch {
            0 => (long)data.Length-offset-2 >= ((width*depth+7L)/8)*height*channels,
            1 => (long)data.Length-offset-2 > 2L*height*channels,
            2 or 3 => data.Length-offset>4, _ => false };
    }

    // Follow the compound file allocation table and directory. A generic OLE signature
    // also identifies Excel and installer files, so require a WordDocument stream with a Word FIB.
    private static bool IsWordCompound(byte[] data)
    {
        var bytes=data.AsSpan();
        if(bytes.Length<1024 || !bytes.StartsWith(new byte[]{0xd0,0xcf,0x11,0xe0,0xa1,0xb1,0x1a,0xe1}) ||
            U16(data,28)!=0xfffe || U16(data,32)!=6) return false;
        int version=U16(data,26), shift=U16(data,30);
        if (!((version==3 && shift==9)||(version==4 && shift==12))) return false;
        int size=1<<shift, sectors=data.Length/size-1;
        if(data.Length%size!=0 || sectors<2) return false;
        var fat=new List<int>();
        int need=I32(data,44), difat=I32(data,68);
        if(need<1 || need>sectors) return false;
        void TakeEntries(int start,int count)
        {
            for(int j=0;j<count && fat.Count<need;j++) fat.Add(I32(data,start+4*j));
        }
        TakeEntries(76,109);
        var visited=new HashSet<int>();
        while(fat.Count<need)
        {
            if(difat<0 || difat>=sectors || !visited.Add(difat)) return false;
            int at=(difat+1)*size;
            TakeEntries(at,size/4-1);
            difat=I32(data,at+size-4);
        }
        if(fat.Any(x=>x<0 || x>=sectors) || fat.Distinct().Count()!=need) return false;
        int Next(int sector)
        {
            int block=sector/(size/4);
            return block>=fat.Count ? -3 : I32(data,(fat[block]+1)*size+(sector%(size/4))*4);
        }
        visited.Clear();
        bool root=false,word=false,table=false;
        for(int sector=I32(data,48);sector!=-2;sector=Next(sector))
        {
            if(sector<0 || sector>=sectors || !visited.Add(sector)) return false;
            int start=(sector+1)*size;
            for(int off=start;off<start+size;off+=128)
            {
                if(data[off+66] is not (2 or 5)) continue;
                int len=U16(data,off+64);
                if(len is <2 or >64 || len%2!=0) return false;
                string name=Encoding.Unicode.GetString(data,off,len-2);
                if(data[off+66]==5) {root|=name=="Root Entry";continue;}
                if(name is "0Table" or "1Table") table=true;
                if(name!="WordDocument") continue;
                long length=BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(off+120));
                int first=I32(data,off+116);
                if(length<4096 || length>data.Length || first<0 || first>=sectors) return false;
                if(word || U16(data,(first+1)*size)!=0xa5ec)return false;
                var streamChain=new HashSet<int>();
                int sectorId=first;
                for(long remaining=length;remaining>0;remaining-=size)
                {
                    if(sectorId<0 || sectorId>=sectors || !streamChain.Add(sectorId))return false;
                    sectorId=Next(sectorId);
                }
                if(sectorId!=-2)return false;
                word=true;
            }
        }
        return root && table && word;
    }
    private static int I32(byte[] bytes,int at)=>BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at));
    private static int U16(byte[] bytes,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));

    private static readonly HashSet<string> UnsafeExtensions=new(StringComparer.OrdinalIgnoreCase)
        {".exe",".msi",".dll",".com",".cmd",".bat",".ps1",".vbs",".js",".jse",".wsf",".scr",".lnk",".hta",".jar",".sys",".reg",".svg",".html",".htm",".iso",".7z",".rar",".zip",".docm",".xlsm",".pptm"};
    // Bound the central directory before ZipArchive allocates entry objects.
    private static bool SmallDirectory(byte[] data)
    {
        for(int end=data.Length-22;end>=Math.Max(0,data.Length-65557);end--)
        {
            if(I32(data,end)!=0x06054b50 || end+22+U16(data,end+20)!=data.Length)continue;
            int count=U16(data,end+10),directory=I32(data,end+16),length=I32(data,end+12);
            if(U16(data,end+4)!=0 || U16(data,end+6)!=0 || U16(data,end+8)!=count ||
                count is <1 or >1024 || directory<0 || length<0 || (long)directory+length!=end)return false;
            int position=directory;
            for(int i=0;i<count;i++)
            {
                if(position>end-46 || I32(data,position)!=0x02014b50)return false;
                int size=46+U16(data,position+28)+U16(data,position+30)+U16(data,position+32);
                if(size>end-position)return false;
                position+=size;
            }
            return position==end;
        }
        return false;
    }
    private static bool ValidArchive(byte[] data,bool word)
    {
        if(!data.AsSpan().StartsWith("PK\x03\x04"u8) || !SmallDirectory(data)) return false;
        try
        {
            using var archive=new ZipArchive(new MemoryStream(data,false),ZipArchiveMode.Read);
            if(archive.Entries.Count is <1 or >1024) return false;
            long total=0; int files=0;
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buffer=new byte[32768];
            foreach(var entry in archive.Entries)
            {
                var name=entry.FullName;
                if(name.Length is 0 or >240 || name.Contains('\\') || name.Contains(':') || name.StartsWith('/') ||
                    name.Any(char.IsControl) || name.TrimEnd('/').Split('/').Any(s=>s is "" or "." or "..") || !names.Add(name) ||
                    ((entry.ExternalAttributes>>16)&0xf000)==0xa000) return false;
                if(name.EndsWith('/')) {if(entry.Length!=0)return false;continue;}
                if(UnsafeExtensions.Contains(Path.GetExtension(name)) || name.EndsWith("vbaProject.bin",StringComparison.OrdinalIgnoreCase)) return false;
                if(entry.Length>100L*1024*1024 || (total+=entry.Length)>200L*1024*1024 ||
                    entry.Length>Math.Max(1024*1024,entry.CompressedLength*200)) return false;
                using var contents=entry.Open();
                long actual=0; int count;
                while((count=contents.Read(buffer))>0)
                {
                    if(actual==0 && count>=2 && (buffer.AsSpan(0,count).StartsWith("MZ"u8) ||
                        buffer.AsSpan(0,count).StartsWith("PK\x03\x04"u8))) return false;
                    if((actual+=count)>entry.Length) return false;
                }
                if(actual!=entry.Length)return false;
                files++;
            }
            if(!word) return files>0;
            XElement? Xml(string name)
            {
                var entry=archive.GetEntry(name);
                if(entry==null || entry.Length>16*1024*1024) return null;
                using var stream=entry.Open();
                using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=16*1024*1024});
                return XElement.Load(reader);
            }
            var types=Xml("[Content_Types].xml");
            XNamespace ct="http://schemas.openxmlformats.org/package/2006/content-types";
            var rel=Xml("_rels/.rels");
            XNamespace rp="http://schemas.openxmlformats.org/package/2006/relationships";
            var doc=Xml("word/document.xml");
            return types?.Elements(ct+"Override").Any(x=>(string?)x.Attribute("PartName")=="/word/document.xml" &&
                (string?)x.Attribute("ContentType")=="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")==true &&
                rel?.Elements(rp+"Relationship").Any(x=>((string?)x.Attribute("Target"))?.TrimStart('/')=="word/document.xml" &&
                    ((string?)x.Attribute("Type"))?.EndsWith("/officeDocument",StringComparison.Ordinal)==true && (string?)x.Attribute("TargetMode")!="External")==true &&
                doc?.Name.LocalName=="document" && doc.Name.NamespaceName is "http://schemas.openxmlformats.org/wordprocessingml/2006/main" or "http://purl.oclc.org/ooxml/wordprocessingml/main";
        }
        catch(Exception ex) when(ex is InvalidDataException or IOException or XmlException or NotSupportedException or ArgumentException) {return false;}
    }
}
