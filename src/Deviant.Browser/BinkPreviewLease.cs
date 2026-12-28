using System.Diagnostics;
using Deviant.Core;

namespace Deviant.Browser;

/// <summary>Uses only the separately installed RAD utility, never a DLL from the game.</summary>
public sealed class BinkPreviewLease : IDisposable
{
    private const long Limit=1L<<30;
    private readonly string directory;
    public string Mp4Path {get;}

    private string InputPath=>Path.Combine(directory,"preview.bk2");
    private BinkPreviewLease(string directory)
    {this.directory=directory;Mp4Path=Path.Combine(directory,"preview.mp4");}
    public static string? InstalledConverter
    {
        get
        {
            var root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if(string.IsNullOrWhiteSpace(root)) return null;
            var path=Path.Combine(root,"RADVideo","radvideo64.exe");
            return File.Exists(path)?path:null;
        }
    }

    public static async Task<BinkPreviewLease> PrepareAsync(ArchiveSnapshot snapshot,BinkMovie movie,CancellationToken token)
    {
        string converter=InstalledConverter??throw new InvalidOperationException("Install the official RAD Video Tools to decode Bink 2 movies.");
        if(movie.PayloadLength>Limit) throw new InvalidOperationException("This movie exceeds the 1 GiB temporary source limit.");
        var directory=Path.Combine(Path.GetTempPath(),"Deviant-Movie-"+Guid.NewGuid().ToString("N"));
        if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<movie.PayloadLength+Limit+64*1024*1024)
            throw new IOException("Not enough temporary disk space for the movie.");
        Directory.CreateDirectory(directory);
        var lease=new BinkPreviewLease(directory);
        try
        {
            await using(var stream=new FileStream(lease.InputPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true))
                await BinkMovieCatalog.ExtractAsync(snapshot,movie,stream,token);
            await RunAsync(converter,["binkconv",lease.InputPath,lease.Mp4Path,"/AutoClose"],lease.Mp4Path,Limit,TimeSpan.FromMinutes(15),token);
            using(var stream=File.OpenRead(lease.Mp4Path))
            {
                byte[] signature=new byte[8];stream.ReadExactly(signature);
                if(!signature.AsSpan(4,4).SequenceEqual("ftyp"u8)) throw new InvalidDataException("RAD did not produce a recognizable MP4.");
            }
            File.Delete(lease.InputPath);
            return lease;
        }
        catch {lease.Dispose();throw;}
    }

    private static async Task RunAsync(string exe,string[] args,string output,long max,TimeSpan timeout,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(exe)!};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("Unable to start local media tool.");
        var watch=Stopwatch.StartNew();
        try
        {
            while(!process.HasExited)
            {
                token.ThrowIfCancellationRequested();
                if(watch.Elapsed>timeout)throw new TimeoutException("Movie conversion timed out.");
                if(File.Exists(output) && new FileInfo(output).Length>max)throw new IOException("Temporary movie output exceeds its storage limit.");
                await Task.Delay(100,token);
            }
            if(process.ExitCode!=0 || !File.Exists(output) || new FileInfo(output).Length is <=0 || new FileInfo(output).Length>max)
                throw new IOException("The media tool did not produce a valid bounded output.");
        }
        finally
        {
            if(!process.HasExited){process.Kill(entireProcessTree:true);await process.WaitForExitAsync(CancellationToken.None);}
        }
    }

    public async Task ExportAsync(string destination,CancellationToken token)
    {
        var target=Path.GetFullPath(destination);
        if(File.Exists(target))throw new IOException("Choose a new MP4 filename; existing files are not overwritten.");
        var partial=target+"."+Guid.NewGuid().ToString("N")+".partial";
        bool owned=false;
        try
        {
            await using(var source=new FileStream(Mp4Path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,true))
            await using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true))
            {owned=true;await source.CopyToAsync(output,token);}
            token.ThrowIfCancellationRequested();File.Move(partial,target,overwrite:false);owned=false;
        }
        finally{if(owned)File.Delete(partial);}
    }

    public void Dispose()
    {
        foreach(var path in new[]{InputPath,Mp4Path})
            try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
        try{Directory.Delete(directory);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
