using System.Security.Cryptography;
using System.Text;
using MoneyFlow.Application;

namespace MoneyFlow.Infrastructure;

/// <summary>Opt-in convenience unlock on this Windows profile. DPAPI protects
/// the account-specific key at rest. Windows Hello verifies each use in the UI.</summary>
public sealed class DriveUnlock
{
    readonly string file;
    readonly byte[] purpose;
    public DriveUnlock(string folder,string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        purpose=SHA256.HashData(Encoding.UTF8.GetBytes("MoneyFlow/drive-unlock/v1/"+subject));
        file=Path.Combine(folder,Convert.ToHexString(purpose)+".hello");
    }
    public bool Enabled => File.Exists(file);
    public void Forget() => File.Delete(file);

    public void Enroll(string recoveryKey,ConsentStatus consent)
    {
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if(consent!=ConsentStatus.Verified)throw new UnauthorizedAccessException();
        if(!recoveryKey.StartsWith("MFKEY1-",StringComparison.Ordinal))throw new InvalidDataException();
        var clear=Convert.FromBase64String(recoveryKey[7..]);
        try
        {
            if(clear.Length!=32)throw new InvalidDataException();
            var encrypted=ProtectedData.Protect(clear,purpose,DataProtectionScope.CurrentUser);
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    output.Write(encrypted);
                    output.Flush(true);
                }
                File.Move(temp,file,true);
            }
            finally { File.Delete(temp); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
    public string Unlock(ConsentStatus consent)
    {
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if(consent!=ConsentStatus.Verified)throw new UnauthorizedAccessException();
        using var input=File.OpenRead(file);
        if(input.Length is <=0 or >65536)throw new InvalidDataException();
        var encrypted=new byte[input.Length];
        input.ReadExactly(encrypted);
        var clear=ProtectedData.Unprotect(encrypted,purpose,DataProtectionScope.CurrentUser);
        try
        {
            if(clear.Length!=32)throw new InvalidDataException();
            return "MFKEY1-"+Convert.ToBase64String(clear);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
