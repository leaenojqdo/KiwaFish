using KiwaFish.AndroidHost;

internal static class Program
{
    private static int Main()
    {
        var failures = 0;
        Run("empty source root round-trips", TestEmptyRoot, ref failures);
        Run("Unicode and reserved characters round-trip", TestUnicodePath, ref failures);
        Run("backslashes normalize to remote separators", TestSeparatorNormalization, ref failures);
        Run("legacy virtual roots migrate to canonical identities", TestLegacyVirtualPath, ref failures);
        Run("traversal and control characters are rejected", TestUnsafePaths, ref failures);
        Run("invalid source identifiers are rejected", TestInvalidSourceIds, ref failures);
        Run("non-canonical and malformed URIs are rejected", TestMalformedUris, ref failures);
        Console.WriteLine($"Remote identity behavior tests: {7 - failures}/7 passed");
        return failures == 0 ? 0 : 1;
    }

    private static void TestEmptyRoot()
    {
        var expected = new RemoteMediaIdentity("u_demo", string.Empty);
        Assert(expected.ToUri() == "kiwafish://remote/u_demo/0", "empty root URI changed");
        Assert(RemoteMediaIdentity.TryParse(expected.ToUri(), out var actual), "root URI did not parse");
        Assert(actual == expected, "root identity did not round-trip");
    }

    private static void TestUnicodePath()
    {
        var expected = new RemoteMediaIdentity("i_42", "Películas/Ánimo 日本語 100%.mkv");
        Assert(RemoteMediaIdentity.TryParse(expected.ToUri(), out var actual), "Unicode URI did not parse");
        Assert(actual == expected, "Unicode path changed during round-trip");
    }

    private static void TestSeparatorNormalization()
    {
        var identity = new RemoteMediaIdentity("u_demo", "Movies\\Film.mkv");
        Assert(identity.RelativePath == "Movies/Film.mkv", "backslash separator was not normalized");
    }

    private static void TestLegacyVirtualPath()
    {
        const string oldPath = "/kiwafish-remote/u_demo/Movies/Film.mkv";
        Assert(RemoteMediaIdentity.TryParseLegacyVirtualPath(oldPath, out var legacy), "legacy path did not parse");
        Assert(legacy.ServerId == "u_demo", "legacy source ID changed");
        Assert(legacy.RelativePath == "Movies/Film.mkv", "legacy relative path changed");
        Assert(RemoteMediaIdentity.TryParseAny(oldPath, out var any) && any == legacy, "combined parser missed legacy path");
        Assert(legacy.ToUri().StartsWith("kiwafish://remote/u_demo/", StringComparison.Ordinal), "legacy path did not convert to opaque URI");
        Assert(!RemoteMediaIdentity.TryParse(oldPath, out _), "canonical parser accepted a legacy path");
    }

    private static void TestUnsafePaths()
    {
        AssertThrows<ArgumentException>(() => new RemoteMediaIdentity("u_demo", "../private.mkv"));
        AssertThrows<ArgumentException>(() => new RemoteMediaIdentity("u_demo", "Movies/../private.mkv"));
        AssertThrows<ArgumentException>(() => new RemoteMediaIdentity("u_demo", "Movies/./Film.mkv"));
        AssertThrows<ArgumentException>(() => new RemoteMediaIdentity("u_demo", "Movies/Film\u0000.mkv"));
        Assert(!RemoteMediaIdentity.TryParseLegacyVirtualPath("/kiwafish-remote/u_demo/../private.mkv", out _), "legacy traversal was accepted");
    }

    private static void TestInvalidSourceIds()
    {
        AssertThrows<ArgumentException>(() => new RemoteMediaIdentity("bad-id", "Film.mkv"));
        AssertThrows<ArgumentException>(() => new RemoteMediaIdentity("U_demo", "Film.mkv"));
        AssertThrows<ArgumentException>(() => new RemoteMediaIdentity(string.Empty, "Film.mkv"));
    }

    private static void TestMalformedUris()
    {
        Assert(!RemoteMediaIdentity.TryParse("kiwafish://remote/u_demo/not-base64!", out _), "malformed payload was accepted");
        Assert(!RemoteMediaIdentity.TryParse("kiwafish://remote/u_demo/0?x=1", out _), "query string was accepted");
        Assert(!RemoteMediaIdentity.TryParse("kiwafish://remote/u_demo/0/", out _), "non-canonical trailing slash was accepted");
    }

    private static void Run(string name, Action test, ref int failures)
    {
        try
        {
            test();
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void AssertThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
