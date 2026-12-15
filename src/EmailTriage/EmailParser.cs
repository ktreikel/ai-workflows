namespace EmailTriage;

/// <summary>
/// Loeb lihtsa tekstivormingus kirja:
/// <code>
/// From: mari@naide.ee
/// Subject: Hinnapäring
/// Date: 2026-12-15 09:00 +02:00
///
/// Kirja sisu…
/// </code>
/// (Päris postkasti lugemine IMAP-iga tuleb 3. etapis.)
/// </summary>
public static class EmailParser
{
    public static Email Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        string from = "", subject = "";
        DateTimeOffset? received = null;
        var i = 0;

        for (; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
            {
                i++;
                break;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
                break; // päist pole – kogu tekst on sisu

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Equals("From", StringComparison.OrdinalIgnoreCase))
                from = value;
            else if (name.Equals("Subject", StringComparison.OrdinalIgnoreCase))
                subject = value;
            else if (name.Equals("Date", StringComparison.OrdinalIgnoreCase)
                     && DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                         System.Globalization.DateTimeStyles.None, out var date))
                received = date;
        }

        var body = string.Join('\n', lines[i..]).Trim();
        return new Email(from, subject, body, received);
    }
}
