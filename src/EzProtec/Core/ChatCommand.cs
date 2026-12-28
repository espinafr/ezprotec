namespace EzProtec.Core;

public static class ChatCommand
{
    /// <summary>
    /// "/pong" vira o comando "pong". "//texto" não é comando: envia "/texto".
    /// </summary>
    /// <returns>O nome do comando em minúsculas, ou null se <paramref name="text"/> é uma mensagem comum.</returns>
    public static string? Parse(ref string text)
    {
        if (!text.StartsWith('/')) return null;
        if (text.StartsWith("//"))
        {
            text = text[1..];
            return null;
        }
        return text[1..].Split((char[]?)null, 2)[0].ToLowerInvariant();
    }
}
