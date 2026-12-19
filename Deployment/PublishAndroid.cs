using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 2 || !int.TryParse(args[0], out int code) || code is < 1 or > 2100000000
    || !Version.TryParse(args[1], out Version? version) || version.Build < 0 || version.Revision >= 0)
{
    Console.Error.WriteLine("Usage: dotnet run --file Deployment/PublishAndroid.cs -- <version-code> <major.minor.patch>");
    return 1;
}

string project = Path.Combine("AppliLeCrocodile.Android", "AppliLeCrocodile.Android.csproj");
string keyStore = Path.GetFullPath(Path.Combine("AppSigning", "LeCrocodile", "lecrocodile-release.keystore"));
string credentials = Path.Combine("AppSigning", "secret.json");
if (!File.Exists(project) || !File.Exists(keyStore) || !File.Exists(credentials))
{
    Console.Error.WriteLine("Run from the solution directory with the release keystore and AppSigning/secret.json in place.");
    return 1;
}

string json = await File.ReadAllTextAsync(credentials);
SigningCredentials? signing = JsonSerializer.Deserialize(json, SigningContext.Default.SigningCredentials);
if (string.IsNullOrWhiteSpace(signing?.Alias) || string.IsNullOrEmpty(signing.Password))
{
    Console.Error.WriteLine("Missing 'alis' or 'password' in AppSigning/secret.json.");
    return 1;
}

string publishDirectory = Path.GetFullPath(Path.Combine("AppliLeCrocodile.Android", "obj", "GooglePlay", $"{version}-{code}"));
string passwordFile = Path.GetTempFileName();
try
{
    // The .NET Android bundle signer supports file: but not env: for AAB passwords.
    await File.WriteAllTextAsync(passwordFile, signing.Password);
    ProcessStartInfo publish = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        ArgumentList =
        {
            "publish", project, "-f", "net10.0-android", "-c", "Release", "-o", publishDirectory,
            "-p:AndroidPackageFormat=aab", "-p:AndroidPackageFormats=aab", "-p:AndroidKeyStore=true",
            $"-p:AndroidSigningKeyStore={keyStore}", $"-p:AndroidSigningKeyAlias={signing.Alias}",
            $"-p:AndroidSigningKeyPass=file:{passwordFile}", $"-p:AndroidSigningStorePass=file:{passwordFile}",
            $"-p:Version={version}", $"-p:ApplicationVersion={code}", $"-p:ApplicationDisplayVersion={version}"
        }
    };
    using Process process = Process.Start(publish) ?? throw new InvalidOperationException("Could not start dotnet publish.");
    await process.WaitForExitAsync();
    if (process.ExitCode != 0)
    {
        return process.ExitCode;
    }
}
finally
{
    File.Delete(passwordFile);
}

string bundle = Directory.EnumerateFiles(publishDirectory, "*-Signed.aab").Single();
string output = Directory.CreateDirectory(Path.Combine("bin", "GooglePlay")).FullName;
string destination = Path.Combine(output, $"LeCrocodile-{version}-{code}-Signed.aab");
File.Copy(bundle, destination, overwrite: true);
Console.WriteLine($"Signed Android App Bundle: {destination}");
return 0;

internal sealed class SigningCredentials
{
    [JsonPropertyName("alis")]
    public string? Alias { get; init; }

    [JsonPropertyName("password")]
    public string? Password { get; init; }
}

[JsonSerializable(typeof(SigningCredentials))]
internal sealed partial class SigningContext : JsonSerializerContext
{
}
