using System.Buffers.Binary;
using System.Diagnostics;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Narrative;

internal static class TimelineBulkCensus
{
    private static uint U32(byte[] data,int p)=>BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p,4));
    // Independent list-header candidate census only: exact duplicate SCRIPT and MOV_MISC name,
    // contiguous SC_FRM_W v0 and exact MOV_ELEM, inside the qualified script body.
    // Never search past a blocked action to resume that list.
    private static IEnumerable<int> Headers(byte[] bytes,int body,int end)
    {
        int scan=body;
        while(scan<=end-16)
        {
            int relative=bytes.AsSpan(scan,end-scan).IndexOf("MOV_MISC"u8);
            if(relative<0)yield break;
            int p=scan+relative;scan=p+8;
            if(end-p<16||U32(bytes,p+8)!=7)continue;
            var length=U32(bytes,p+12);if(length>65536||end-p<61L+length)continue;
            int n=(int)length,start=p-45-n;
            if(start<body||!bytes.AsSpan(start,8).SequenceEqual("SCRIPT  "u8)||U32(bytes,start+8)!=5||U32(bytes,start+12)!=length)continue;
            if(!bytes.AsSpan(start+16,n).SequenceEqual(bytes.AsSpan(p+16,n))||bytes.AsSpan(start+16+n,5).IndexOfAnyExcept((byte)0)>=0)continue;
            int sc=p-24;
            if(!bytes.AsSpan(sc,8).SequenceEqual("SC_FRM_W"u8)||U32(bytes,sc+8)!=0||U32(bytes,sc+12)!=0)continue;
            int list=p+45+n;
            if(!bytes.AsSpan(list,8).SequenceEqual("MOV_ELEM"u8)||U32(bytes,list+8)!=1)continue;
            yield return p;
        }
    }
    public static async Task RunAsync(ArchiveSnapshot snapshot)
    {
        using var time=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=time.Token;var watch=Stopwatch.StartNew();
        var source=snapshot.Records.Where(r=>r.Type==4288).ToArray();var resolver=new ArchiveResourceResolver(snapshot);var reader=new MovieTimelineReader();
        int visited=0,oversize=0,invalid=0,noTrailer=0,headerless=0,headerRejected=0,lists=0,complete=0,partial=0,zero=0;
        long bytesRead=0,declared=0,supported=0,unknown=0;
        var classes=new Dictionary<uint,int>();var blocks=new Dictionary<string,int>();var examples=new List<string>();
        try{foreach(var r in source)
        {
            token.ThrowIfCancellationRequested();visited++;
            if(r.Validity!=ResourceValidity.Valid||r.StoredSize<=0){invalid++;continue;}
            if(r.StoredSize>MovieTimelineReader.MaximumBulkInputBytes){oversize++;continue;}
            if(bytesRead+r.StoredSize>512L*1024*1024)break;
            try
            {
                var bytes=await resolver.ReadAsync(new(snapshot.IndexContentId,r.Ordinal),0,(int)r.StoredSize,token);bytesRead+=bytes.Length;
                _=MovieCinematicBulkIndex.ParseOuterReferences(bytes,out int body);
                var trailer=MovieCinematicBulkIndex.FindTrailer(bytes,body,token);if(trailer is null){noTrailer++;continue;}
                var headers=Headers(bytes,body,trailer.Value).ToArray();if(headers.Length==0){headerless++;continue;}
                foreach(var offset in headers)
                {
                    token.ThrowIfCancellationRequested();MovieTimelineDocument d;
                    try{d=reader.DecodePrefix(r.Type,bytes,offset,trailer.Value,token);}catch(InvalidDataException){headerRejected++;continue;}
                    lists++;declared+=d.DeclaredActionCount;supported+=d.Actions.Count;unknown+=d.DeclaredActionCount-d.Actions.Count;
                    if(d.Complete){complete++;if(d.DeclaredActionCount==0)zero++;}else partial++;
                    foreach(var a in d.Actions){classes[a.ClassId]=classes.GetValueOrDefault(a.ClassId)+1;}
                    if(d.BlockedAction is {} block)
                    {
                        string key=block.ClassId is uint cls?$"0x{cls:X}/{block.Sections}":"truncated header";
                        blocks[key]=blocks.GetValueOrDefault(key)+1;
                    }
                    if(r.Ordinal is 238101 or 238437 or 232613)examples.Add($"{r.Ordinal} {offset} {d.StoredMovieName}: {d.Actions.Count}/{d.DeclaredActionCount}, stopped {d.BlockedAction?.ClassId:X} at {d.BlockedAction?.Offset}");
                }
            }
            catch(Exception e) when(e is InvalidDataException or IOException or ArchiveException){invalid++;}
        }}catch(OperationCanceledException)when(time.IsCancellationRequested){}
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{source=source.Length,visited,oversize,invalid,noTrailer,headerless,headerRejected,lists,complete,partial,zero,bytesRead,declared,supported,unknown,seconds=watch.Elapsed.TotalSeconds,classes,blocks=blocks.OrderByDescending(x=>x.Value).Take(20),examples}));
    }
}
