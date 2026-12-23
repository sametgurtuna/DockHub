using DockHub.Core.Voice;

namespace DockHub.Core.Tests;

public class VoiceCommandTests
{
    [Theory]
    [InlineData("Spotify'ı aç.", VoiceKind.OpenApp, "Spotify")]
    [InlineData("Not defteri uygulamasını aç", VoiceKind.OpenApp, "Not defteri")]
    [InlineData("Open Visual Studio Code", VoiceKind.OpenApp, "Visual Studio Code")]
    [InlineData("İş çalışma alanına geç", VoiceKind.Workspace, "İş")]
    [InlineData("Switch to workspace Games", VoiceKind.Workspace, "Games")]
    [InlineData("Not al süt ve ekmek al", VoiceKind.Note, "süt ve ekmek al")]
    [InlineData("take a note buy milk", VoiceKind.Note, "buy milk")]
    [InlineData("Asistana sor yarın hava nasıl?", VoiceKind.Ask, "yarın hava nasıl")]
    [InlineData("fatura dosyası ara", VoiceKind.Search, "fatura dosyası")]
    [InlineData("yarın hava nasıl", VoiceKind.Search, "yarın hava nasıl")]
    [InlineData("McDonald's order", VoiceKind.Search, "McDonald's order")]
    [InlineData("", VoiceKind.Search, "")]
    [InlineData("aç", VoiceKind.Search, "aç")]
    [InlineData("Öffne Spotify", VoiceKind.OpenApp, "Spotify")]
    [InlineData("Visual Studio Code öffnen", VoiceKind.OpenApp, "Visual Studio Code")]
    [InlineData("Suche nach Rechnung", VoiceKind.Search, "Rechnung")]
    [InlineData("Abre Spotify", VoiceKind.OpenApp, "Spotify")]
    [InlineData("Anota comprar leche", VoiceKind.Note, "comprar leche")]
    public void Sentences_with_words(string spoken, VoiceKind kind, string text)
    {
        var command = VoiceCommands.Parse(spoken);
        Assert.Equal((kind, text), (command.Kind, command.Text));
    }

    [Theory]
    [InlineData("Sesi 30 yap", 30)]
    [InlineData("sesi yüzde otuz beş yap", 35)]
    [InlineData("sesi %50'ye getir", 50)]
    [InlineData("Set the volume to 100 percent", 100)]
    [InlineData("volume twenty five", 25)]
    [InlineData("Lautstärke auf 40 Prozent", 40)]
    [InlineData("Lautstärke dreißig", 30)]
    [InlineData("Pon el volumen al 20 por ciento", 20)]
    public void Volume_to_a_level(string spoken, int percent) => Assert.Equal(new VoiceCommand(VoiceKind.SetVolume, Number: percent), VoiceCommands.Parse(spoken));

    [Theory]
    [InlineData("volume 300")]
    [InlineData("volume of a sphere 30")]
    [InlineData("volume")]
    public void Not_a_level(string spoken) => Assert.Equal(VoiceKind.Search, VoiceCommands.Parse(spoken).Kind);

    [Fact]
    public void Switches_and_steps()
    {
        Assert.Equal(new VoiceCommand(VoiceKind.ChangeVolume, Number: 10), VoiceCommands.Parse("Sesi yükselt"));
        Assert.Equal(new VoiceCommand(VoiceKind.ChangeVolume, Number: -10), VoiceCommands.Parse("Sesi kıs."));
        Assert.Equal(new VoiceCommand(VoiceKind.Mute, On: true), VoiceCommands.Parse("SESSİZE AL"));
        Assert.Equal(new VoiceCommand(VoiceKind.Mute, On: false), VoiceCommands.Parse("sesi aç"));
        Assert.Equal(new VoiceCommand(VoiceKind.Dark, On: true), VoiceCommands.Parse("Koyu temaya geç"));
        Assert.Equal(new VoiceCommand(VoiceKind.Dark, On: false), VoiceCommands.Parse("Light mode"));
        Assert.Equal(VoiceKind.Next, VoiceCommands.Parse("Sonraki şarkı").Kind);
        Assert.Equal(VoiceKind.PlayPause, VoiceCommands.Parse("müziği durdur").Kind);
        Assert.Equal(VoiceKind.Settings, VoiceCommands.Parse("Ayarları aç").Kind);
        Assert.Equal(VoiceKind.Notifications, VoiceCommands.Parse("Bildirimleri göster").Kind);
    }

    /// <summary>What can't be taken back is never done from a sentence: it ends in the search.</summary>
    [Theory]
    [InlineData("bilgisayarı kapat")]
    [InlineData("shut down the computer")]
    [InlineData("restart")]
    [InlineData("oturumu kapat")]
    public void Nothing_drastic(string spoken) => Assert.Equal(VoiceKind.Search, VoiceCommands.Parse(spoken).Kind);
}
