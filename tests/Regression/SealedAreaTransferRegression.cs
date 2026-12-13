using AltMate;

internal static class SealedAreaTransferRegression
{
    internal static void Run()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        const string ja = "封鎖空間へ強制転送します。\n今すぐ移動しますか？";
        const string en = "Move immediately to sealed area?";
        Require(SealedAreaTransferPolicy.MatchesPrompt(ja, "封鎖空間へ強制転送します。\r\n 今すぐ移動しますか？"),
            "match official Japanese prompt with UI spacing");
        Require(SealedAreaTransferPolicy.MatchesPrompt(en, "Move immediately to\u00a0sealed area?"),
            "match English prompt with UI spacing");
        Require(!SealedAreaTransferPolicy.MatchesPrompt(ja, "封鎖空間から退出しますか？"),
            "do not approve unrelated exits");
        Require(!SealedAreaTransferPolicy.MatchesPrompt(ja, "デジョンを使用しますか？"),
            "do not approve Return");
        Require(!SealedAreaTransferPolicy.MatchesPrompt(ja, ja + "別の操作を行います"),
            "do not accept a substring match");
        Require(!SealedAreaTransferPolicy.MatchesPrompt(null, ja) &&
                !SealedAreaTransferPolicy.MatchesPrompt(ja, null), "missing game text fails closed");
        Console.WriteLine("PASS: sealed-area confirmation matches only the exact official prompt, regardless of UI whitespace.");
    }
}
