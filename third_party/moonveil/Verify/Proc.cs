using System.Diagnostics;
using System.Text;
using MoonVeil.Core;

namespace MoonVeil.Core.Verify;

internal sealed record ProcResult(byte[] Out, byte[] Err, int ExitCode, bool TimedOut)
{
    public string OutText => Encoding.UTF8.GetString(Out);
    public string ErrText => Encoding.UTF8.GetString(Err);
}

internal static class Proc
{
    public static ProcResult Run(byte[] source, string workdir, int timeoutMs)
    {
        string path = Path.Combine(workdir, Path.GetRandomFileName() + ".luau");
        File.WriteAllBytes(path, source);
        try
        {
            var psi = new ProcessStartInfo(Luau.Exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(path);
            using var p = new Process { StartInfo = psi };
            p.Start();
            using var outData = new MemoryStream();
            using var errData = new MemoryStream();
            Task outReader = p.StandardOutput.BaseStream.CopyToAsync(outData);
            Task errReader = p.StandardError.BaseStream.CopyToAsync(errData);
            bool timedOut = !p.WaitForExit(timeoutMs);
            if (timedOut)
            {
                try { p.Kill(true); } catch (InvalidOperationException) { } catch (NotSupportedException) { }
                p.WaitForExit(2000);
                Task.WaitAll(new[] { outReader, errReader }, 2000);
            }
            else
            {
                Task.WaitAll(outReader, errReader);
                p.WaitForExit();
            }
            return new ProcResult(outData.ToArray(), errData.ToArray(), timedOut ? -1 : p.ExitCode, timedOut);
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
