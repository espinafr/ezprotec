using System.Net;

namespace EzProtec.Core;

public static class AddressBar
{
    /// <summary>Transforma o que foi digitado em um endereço http(s) ou, se não parecer um, em uma busca.</summary>
    public static string ToUrl(string typed)
    {
        typed = typed.Trim();
        if (typed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || typed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            if (Uri.TryCreate(typed, UriKind.Absolute, out var full)) return full.AbsoluteUri;

        // "file:", "javascript:" e afins não viram endereço: caem na busca.
        if (!typed.Any(char.IsWhiteSpace) && Uri.TryCreate("https://" + typed, UriKind.Absolute, out var uri) && uri.UserInfo == "")
        {
            var internalHost = uri.Host == "localhost" || (IPAddress.TryParse(uri.Host, out var ip) && ChatNode.IsPrivate(ip));
            // Uri aceita "123" como IP; só vale como endereço o que foi escrito com ponto.
            if (uri.Host == "localhost" || (uri.Host.Contains('.') && typed.Split('/', ':')[0].Contains('.')))
                return (internalHost ? new Uri("http://" + typed) : uri).AbsoluteUri;
        }
        return "https://www.google.com/search?q=" + Uri.EscapeDataString(typed);
    }
}
