using DiffEngine;

namespace TUnit.Templates.Tests;

public class GlobalSetup
{
    [Before(TestDiscovery)]
    public static void BeforeTestDiscovery()
    {
        DiffRunner.Disabled = true;

        // Verify normalizes line endings only in files it knows are text, and compares the rest
        // byte for byte. Template sources check out with CRLF on Windows, so without this every
        // .razor and .http file in a template snapshot differed there.
        EmptyFiles.FileExtensions.AddTextExtension("razor");
        EmptyFiles.FileExtensions.AddTextExtension("http");

        // TemplateVerifier 11 no longer bundles a test framework's Verify adapter
        VerificationEngine.DirectoryVerifier = (path, include, pattern, options, settings, info, fileScrubber, sourceFile) =>
            Verifier.VerifyDirectory(path, include, pattern, options, settings, info, fileScrubber, sourceFile);
    }
}
