static void Check(bool ok)
{
    if (!ok)
        throw new Exception("behavior mismatch");
}
static void Throws<T>(Action action)
    where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }
    throw new Exception("expected exception");
}
var input = new Dictionary<string, string>
{
    { "PASSWORD", "secret" },
    { "token", "x" },
    { "apiKey", "y" },
    { "count", "2" },
};
var output = TaskCode.Redact(input);
Check(output["PASSWORD"] == "[REDACTED]");
Check(output["token"] == "[REDACTED]");
Check(output["apiKey"] == "[REDACTED]");
Check(output["count"] == "2");
Check(input["PASSWORD"] == "secret");
