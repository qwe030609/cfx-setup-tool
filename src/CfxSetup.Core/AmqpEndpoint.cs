using System.Globalization;
using System.Text.RegularExpressions;

namespace CfxSetup.Core
{
    /// <summary>amqp://主機:埠號</summary>
    public sealed class AmqpEndpoint
    {
        private static readonly Regex Pattern = new Regex(
            @"\Aamqp://([A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?):([0-9]{1,5})\z", RegexOptions.CultureInvariant);

        public string Host { get; }
        public int Port { get; }

        public AmqpEndpoint(string host, int port)
        {
            Host = host;
            Port = port;
        }

        public static AmqpEndpoint? Parse(string? text)
        {
            var match = Pattern.Match(text ?? "");
            if (!match.Success)
                return null;

            int port = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            return IsValidPort(port) ? new AmqpEndpoint(match.Groups[1].Value, port) : null;
        }

        public static bool IsValidPort(int port) => port >= 1 && port <= 65535;

        public override string ToString() => $"amqp://{Host}:{Port.ToString(CultureInfo.InvariantCulture)}";
    }
}
