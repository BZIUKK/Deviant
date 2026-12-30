using System.Buffers.Binary;
using Deviant.Core;

namespace Deviant.Formats.Animation;

/// <summary>Separate native scalar source channel. No bone, morph or render interpretation.</summary>
public sealed record AnimationSecondaryTrack(uint Key,ushort StoredIndex,ushort NativeVectorIndex,byte Flags,
    uint? AnchorOffset,uint? DeltaOffset,uint? CoefficientOffset,float? ConstantValue)
{
    public bool Dynamic=>(Flags&0x0b)!=0;
}

/// <summary>Optional v14 wide secondary float source samples, independently checked against native
/// indexed vector metadata and the exact sequential stream widths. Primary TRS remains independent.</summary>
public sealed class AnimationSecondaryWideSamples:IDisposable
{
    private float[]? values;
    private IDisposable? memory;
    private AnimationSecondaryWideSamples(AnimationVersion14Timing timing,uint window,AnimationSecondaryTrack[] tracks,float[] values,IDisposable memory)
    {Timing=timing;FramesPerWindow=window;Tracks=Array.AsReadOnly(tracks);this.values=values;this.memory=memory;}
    public AnimationVersion14Timing Timing{get;}
    public uint FramesPerWindow{get;}
    public IReadOnlyList<AnimationSecondaryTrack> Tracks{get;}
    public float RawSample(int frame,int track)
    {
        ObjectDisposedException.ThrowIf(values is null,this);
        if((uint)frame>=Timing.Count||(uint)track>=Tracks.Count)throw new ArgumentOutOfRangeException(nameof(frame));
        return values[checked(frame*Tracks.Count+track)];
    }
    public float Sample(float seconds,int track)
    {
        var span=AnimationFrameIntervals.At(Timing,FramesPerWindow,seconds);
        float a=RawSample(span.First,track),b=RawSample(span.Second,track);
        return Finite(a+(b-a)*span.Fraction);
    }
    public void Dispose(){values=null;Interlocked.Exchange(ref memory,null)?.Dispose();}

    public static AnimationSecondaryWideSamples? ReadOptional(AnimationVersion14Layout layout,AnimationVersion14StreamDescriptor descriptor,
        ReadOnlyMemory<byte> stream,Func<long,string,IDisposable> reserve,out string? diagnostic,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();diagnostic=null;
        int count=descriptor.SecondaryFlags.Length;if(count==0)return null;
        IDisposable? memory=null;
        try
        {
            if(layout.Timing is not {} timing||(layout.Flags&0x800)==0||timing.Count<2||
                count>8192||(long)count*timing.Count>AnimationWideSamples.MaximumSamples||
                stream.Length!=(long)descriptor.Sizing.AlignedSourceByteLength||descriptor.Sizing.PostWordK==0||
                descriptor.ConstantVectors.Length%16!=0||descriptor.Sizing.PostWordK!=1&&(descriptor.CoefficientLow.Length!=1024||descriptor.CoefficientHigh.Length!=1024))
                throw new InvalidDataException("SecondaryScalarProfileUnsupported");
            var tables=layout.Tables.Where(t=>t.Kind=="0x400+0x40").Take(2).ToArray();var table=tables.Length==1?tables[0]:null;
            if(table is null||table.DeclaredCount!=count||table.Rows.Count!=count||table.SerializedStride!=8)
                throw new InvalidDataException("SecondaryScalarTableMismatch");
            // Native primary widths are the independent leading bytes in each stream frame.
            int primaryAnchor=0,primaryDelta=0,primaryCoefficient=0;
            foreach(byte f in descriptor.PrimaryFlags.Span)
            {
                token.ThrowIfCancellationRequested();
                if((f&16)==0)throw new InvalidDataException("SecondaryScalarPrimaryWidthUnavailable");
                if((f&2)!=0){primaryAnchor+=8;primaryDelta+=4;primaryCoefficient++;}
                if((f&1)!=0){primaryAnchor+=12;primaryDelta+=3;primaryCoefficient+=3;}
                if((f&8)!=0){primaryAnchor+=12;primaryDelta+=3;primaryCoefficient+=3;}
            }
            memory=reserve(checked((long)count*timing.Count*4+count*128L+4096),"secondary animation scalar samples");
            var tracks=new AnimationSecondaryTrack[count];int dynamicIndex=0;uint previous=0;
            var vectors=descriptor.ConstantVectors.Span;uint window=descriptor.Sizing.PostWordK;
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();var row=table.Rows[i];byte flags=descriptor.SecondaryFlags.Span[i];
                if(row.Ordinal!=i||row.Fields.Count!=3||row.Fields[0] is not {RowOffset:0,Width:4}||
                    row.Fields[1] is not {RowOffset:4,Width:2}||row.Fields[2] is not {RowOffset:6,Width:2})
                    throw new InvalidDataException("SecondaryScalarRowProfileUnsupported");
                uint key=row.Fields[0].Bits;if(i!=0&&key<=previous)throw new InvalidDataException("SecondaryScalarKeysAmbiguous");previous=key;
                ushort stored=checked((ushort)row.Fields[1].Bits),index=checked((ushort)row.Fields[2].Bits);
                bool dynamic=(flags&0x0b)!=0;
                if(index==0||dynamic&&(flags&16)==0)throw new InvalidDataException("SecondaryScalarVectorProfileUnsupported");
                int at=checked((index-1)*16);
                if(at>vectors.Length-16)throw new InvalidDataException("SecondaryScalarVectorIndexInvalid");
                if(dynamic)
                {
                    uint anchor=BinaryPrimitives.ReadUInt32LittleEndian(vectors[at..]);
                    uint delta=BinaryPrimitives.ReadUInt32LittleEndian(vectors[(at+4)..]);
                    uint coeff=BinaryPrimitives.ReadUInt32LittleEndian(vectors[(at+8)..]);
                    if(anchor!=(uint)(primaryAnchor+dynamicIndex*4)||
                       window!=1&&(delta!=(uint)(primaryDelta+dynamicIndex)||coeff!=(uint)(primaryCoefficient+dynamicIndex)))
                        throw new InvalidDataException($"SecondaryScalarVectorOffsetMismatch:{i}");
                    tracks[i]=new(key,stored,index,flags,anchor,delta,coeff,null);dynamicIndex++;
                }
                else
                {
                    int constant=checked(index*16);
                    if(constant>vectors.Length-16)throw new InvalidDataException("SecondaryScalarConstantIndexInvalid");
                    tracks[i]=new(key,stored,index,flags,null,null,null,Finite(BinaryPrimitives.ReadSingleLittleEndian(vectors[constant..])));
                }
            }
            if((ulong)(primaryAnchor+dynamicIndex*4)!=descriptor.Sizing.SizeA||
               (ulong)(primaryDelta+dynamicIndex)!=descriptor.Sizing.SizeB||
               window!=1&&(ulong)((primaryCoefficient+dynamicIndex+3)&~3)!=descriptor.Sizing.SizeC)
                throw new InvalidDataException("SecondaryScalarSequentialWidthMismatch");
            var values=new float[checked(count*timing.Count)];
            int sizeA=checked((int)descriptor.Sizing.SizeA),sizeB=checked((int)descriptor.Sizing.SizeB),sizeC=checked((int)descriptor.Sizing.SizeC);
            int frame=0,cursor=0;
            while(frame<timing.Count)
            {
                token.ThrowIfCancellationRequested();int n=Math.Min(checked((int)Math.Min(window,(uint)timing.Count)),timing.Count-frame);
                int anchorStart=checked(cursor+sizeC),windowEnd=checked(anchorStart+sizeA+(n-1)*sizeB);
                if(windowEnd>(long)descriptor.Sizing.LogicalByteLength||windowEnd>stream.Length)
                    throw new InvalidDataException("SecondaryScalarWindowOutOfBounds");
                for(int i=0;i<count;i++)
                {
                    token.ThrowIfCancellationRequested();var track=tracks[i];
                    float a=track.Dynamic?Finite(BinaryPrimitives.ReadSingleLittleEndian(stream.Span[(anchorStart+(int)track.AnchorOffset!.Value)..])):track.ConstantValue!.Value;
                    values[frame*count+i]=a;
                    for(int local=1;local<n;local++)
                    {
                        if((local&255)==0)token.ThrowIfCancellationRequested();
                        float value=a;
                        if(track.Dynamic)
                        {
                            int coef=stream.Span[cursor+(int)track.CoefficientOffset!.Value]*4;
                            float low=Finite(BinaryPrimitives.ReadSingleLittleEndian(descriptor.CoefficientLow.Span[coef..]));
                            float high=Finite(BinaryPrimitives.ReadSingleLittleEndian(descriptor.CoefficientHigh.Span[coef..]));
                            int deltaStart=checked(anchorStart+sizeA+(local-1)*sizeB);
                            byte q=stream.Span[deltaStart+(int)track.DeltaOffset!.Value];
                            // Native scalar path uses divss by 255f, not a guessed normalized weight/clamp.
                            float delta=Finite((q/255f)*(high-low)+low);
                            value=Finite(a+delta);
                        }
                        values[(frame+local)*count+i]=value;
                    }
                }
                cursor=windowEnd;frame+=n;
            }
            if((ulong)cursor!=descriptor.Sizing.LogicalByteLength)throw new InvalidDataException("SecondaryScalarCursorMismatch");
            token.ThrowIfCancellationRequested();
            var result=new AnimationSecondaryWideSamples(timing,window,tracks,values,memory);memory=null;return result;
        }
        catch(ArchiveException e) when(e.Code=="AssetMemoryLimit"){diagnostic="SecondaryScalarMemoryLimit";return null;}
        catch(InvalidDataException e){diagnostic=e.Message;return null;}
        catch(OverflowException){diagnostic="SecondaryScalarArithmeticOverflow";return null;}
        finally{memory?.Dispose();}
    }
    private static float Finite(float value)=>float.IsFinite(value)?value:throw new InvalidDataException("SecondaryScalarNonfinite");
}
