#:project ../src/CutSight.Core/CutSight.Core.csproj
#:property PublishAot=false
// Signs the files of a version, for the update from inside the viewer (SignedList in Core, Updates).
//
//   dotnet run tools/sign-files.cs -- x.y.z|test COMMIT LIST FILE…
//
// LIST is the file to write. The private key (ECDSA P-256, PKCS#8 in base64, on one line) comes from the variable CUTSIGHT_UPDATE_KEY; in the CI
// from the secret of that name. It is never printed. The list is read back with the public keys in the viewer: a wrong secret fails here, not at the users.
using System.Security.Cryptography;
using CutSight.Core.Updates;

if (args.Length < 4)
{
    Console.Error.WriteLine("dotnet run tools/sign-files.cs -- x.y.z|test COMMIT LIST FILE…");
    return 2;
}
using var key = ECDsa.Create();
try
{
    key.ImportPkcs8PrivateKey(Convert.FromBase64String(Environment.GetEnvironmentVariable("CUTSIGHT_UPDATE_KEY") ?? ""), out _);
}
catch (Exception ex) when (ex is FormatException or CryptographicException)
{
    Console.Error.WriteLine("CUTSIGHT_UPDATE_KEY is not a private key."); // without the exception: nothing of the variable goes into a log
    return 1;
}
var files = new List<ReleaseFile>();
foreach (string path in args[3..])
{
    await using var file = File.OpenRead(path);
    files.Add(new ReleaseFile(Path.GetFileName(path), "", file.Length, Convert.ToHexStringLower(await SHA256.HashDataAsync(file))));
}
byte[] text = System.Text.Encoding.UTF8.GetBytes(new SignedList(args[0] == "test" ? null : Version.Parse(args[0]), args[1], DateTimeOffset.UtcNow, files).Sign(key));
try
{
    SignedList.Read(text);
}
catch (UpdateException)
{
    Console.Error.WriteLine("CUTSIGHT_UPDATE_KEY is not the key that CutSight trusts (SignedList.Keys).");
    return 1;
}
await File.WriteAllBytesAsync(args[2], text);
Console.WriteLine($"{files.Count} files signed: {args[2]}");
return 0;
