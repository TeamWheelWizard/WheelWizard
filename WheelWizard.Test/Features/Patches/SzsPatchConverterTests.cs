using System.Text.Json;
using WheelWizard.Features.Archives;
using WheelWizard.Features.Patches;

namespace WheelWizard.Test.Features.Patches;

public class SzsPatchConverterTests
{
    [Fact]
    public void RepackedArchiveWithoutDotFolderOnlyReplacesChangedMembers()
    {
        // Stock archives keep their files under a "." folder; this mod was repacked without it.
        var baseline = new BaselineEntry
        {
            Kind = "szs",
            ArchiveTag = "Menu",
            RelativePath = "Scene/UI/Menu.szs",
            WholeFileHash = "0",
            Members = JsonSerializer.Deserialize<List<object[]>>(
                """
                [
                  ["./control/ctrl/CharacterSelectName.brctr", 4, "stock"],
                  ["./control/timg/icon.tpl", 4, "stock"]
                ]
                """
            ),
        };
        var decoder = Substitute.For<ISzsArchiveDecoder>();
        decoder
            .TryDecodeU8Archive(Arg.Any<byte[]>())
            .Returns(
                new DecodedArchive(
                    new Dictionary<string, byte[]>
                    {
                        ["control/ctrl/CharacterSelectName.brctr"] = [1, 2, 3, 4],
                        ["control/timg/icon.tpl"] = [5, 6, 7, 8],
                    }
                )
            );

        var result = new SzsPatchConverter(decoder).AnalyzeAgainstBaseline(baseline, "Menu.szs", [0]);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            ["[control][ctrl]CharacterSelectName.brctr.Menu", "[control][timg]icon.tpl.Menu"],
            result.Value.Entries.Select(entry => entry.ExportPath)
        );
    }
}
