namespace EmailTriage.Tests;

public class EmailParserTests
{
    [Fact]
    public void Parses_headers_date_and_body()
    {
        var email = EmailParser.Parse("""
            From: mari@naide.ee
            Subject: Hinnapäring
            Date: 2026-12-15 09:12 +02:00

            Tere!

            Soovime pakkumist.
            """);

        Assert.Equal("mari@naide.ee", email.From);
        Assert.Equal("Hinnapäring", email.Subject);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 9, 12, 0, TimeSpan.FromHours(2)), email.ReceivedAt);
        Assert.Equal("Tere!\n\nSoovime pakkumist.", email.Body);
    }

    [Fact]
    public void Text_without_headers_is_all_body()
    {
        var email = EmailParser.Parse("Lihtsalt tekst ilma päisteta.");

        Assert.Equal("", email.From);
        Assert.Null(email.ReceivedAt);
        Assert.Equal("Lihtsalt tekst ilma päisteta.", email.Body);
    }

    [Fact]
    public void Handles_windows_line_endings()
    {
        var email = EmailParser.Parse("From: a@b.ee\r\nSubject: Test\r\n\r\nSisu");

        Assert.Equal("Test", email.Subject);
        Assert.Equal("Sisu", email.Body);
    }
}
