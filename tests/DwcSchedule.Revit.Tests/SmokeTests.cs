using Autodesk.Revit.UI;
using NUnit.Framework;

namespace DwcSchedule.Revit.Tests;

public class SmokeTests
{
    [Test]
    public void Revit_is_2026(UIApplication app) => Assert.That(app.Application.VersionNumber, Is.EqualTo("2026"));
}
