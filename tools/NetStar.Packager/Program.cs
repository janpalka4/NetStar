using System.IO.Compression;

if (args.Length < 2)
{
    Console.WriteLine("Usage: NetStar.Packager <plugin-output-dir> <output-file.nspkg>");
    return 1;
}

var sourceDir = Path.GetFullPath(args[0]);
var outputFile = Path.GetFullPath(args[1]);

if (!Directory.Exists(sourceDir))
{
    Console.Error.WriteLine($"Source directory not found: {sourceDir}");
    return 1;
}

if (File.Exists(outputFile))
{
    File.Delete(outputFile);
}

ZipFile.CreateFromDirectory(sourceDir, outputFile);
Console.WriteLine($"Packaged plugin to {outputFile}");
return 0;
