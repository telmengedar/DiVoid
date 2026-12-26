#nullable enable
using System.Text.RegularExpressions;
using Backend.Models.Guides;
using Backend.tests.Fixtures;
using Pooshit.Json;

namespace Backend.tests.Tests;

/// <summary>
/// checks the guides which ship with the product
/// </summary>
[TestFixture, Parallelizable]
public class GuideFilesTests {

    static GuideDefinition[] Manifest() => Json.Read<GuideDefinition[]>(File.ReadAllText(Path.Combine(GuideEnvironment.ShippedDirectory, "manifest.json")));

    static string Text(GuideDefinition guide) => File.ReadAllText(Path.Combine(GuideEnvironment.ShippedDirectory, guide.File));

    [Test, Parallelizable]
    public void Manifest_ShippedGuides_HoldAtMostSixThousandCharactersEach() {
        GuideDefinition[] guides = Manifest();

        Assert.That(guides, Has.Length.EqualTo(7));
        Assert.That(guides.Select(g => Text(g).Length), Is.All.InRange(1, 6000));
    }

    [Test, Parallelizable]
    public void Manifest_GuideNamesInTexts_AreAllInTheManifest() {
        GuideDefinition[] guides = Manifest();

        string[] mentioned = guides.SelectMany(g => Regex.Matches(Text(g), "DiVoid guide: [^`\"\\n]+").Select(m => m.Value)).Distinct().ToArray();

        Assert.That(mentioned, Is.Not.Empty);
        Assert.That(mentioned, Is.SubsetOf(guides.Select(g => g.Name)));
    }

    [Test, Parallelizable]
    public void Manifest_GettingStarted_NamesEveryOtherGuide() {
        GuideDefinition[] guides = Manifest();

        string start = Text(guides.Single(g => g.Onboarding));

        Assert.Multiple(() => {
            foreach (GuideDefinition guide in guides.Where(g => !g.Onboarding))
                Assert.That(start, Does.Contain($"`{guide.Name}`"));
        });
    }
}
