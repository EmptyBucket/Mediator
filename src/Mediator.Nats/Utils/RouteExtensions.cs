using Mediator.Pipes.Utils;

namespace Mediator.Nats.Utils;

public static class RouteExtensions
{
    public static string ToMqSubject(this Route route)
    {
        var chars = route.ToString().ToCharArray();

        for (var i = 0; i < chars.Length; i++)
            chars[i] = chars[i] switch
            {
                '*' or '>' => '_',
                _ when char.IsWhiteSpace(chars[i]) => '_',
                _ when char.IsControl(chars[i]) => '_',
                _ => chars[i]
            };

        return new string(chars);
    }

    public static string ToStreamSubject(this Route route)
    {
        var chars = route.ToString().ToCharArray();

        for (var i = 0; i < chars.Length; i++)
            chars[i] = chars[i] switch
            {
                '.' or '*' or '>' or '/' or '\\' => '_',
                _ when char.IsWhiteSpace(chars[i]) => '_',
                _ when char.IsControl(chars[i]) => '_',
                _ => chars[i]
            };

        return new string(chars);
    }
}