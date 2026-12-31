using AngleSharp.Dom;
using Bunit;
using FWO.Ui.Shared;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests of the logo of BeO, the AI assistant: hidden from screen readers, extra classes, colours only by class
    /// (from the theme) and a ring of the same shape as the plumage below it.
    /// </summary>
    [TestFixture]
    internal class UiBeoLogoTest
    {
        private const string kLogo = "svg.beo-logo";
        private const string kShapes = "svg.beo-logo > *";
        private const string kRing = "path.beo-outline";
        private const string kPlumage = "path.beo-plumage";
        private const string kPathAttribute = "d";

        private static readonly List<string> kParts =
            ["beo-outline", "beo-plumage", "beo-gloss", "beo-wattle", "beo-bill", "beo-bill-tip", "beo-eye", "beo-pupil"];

        private static readonly List<string> kColourAttributes = ["fill", "stroke", "style", "color", "opacity"];
        private static readonly List<string> kPlainClasses = ["beo-logo"];
        private static readonly List<string> kAvatarClasses = ["beo-logo", "beo-logo-avatar", "me-2"];

        private BunitContext context = null!;

        [SetUp]
        public void SetUp()
        {
            context = new BunitContext();
        }

        [TearDown]
        public void TearDown()
        {
            context.Dispose();
        }

        [Test]
        public void Logo_IsHiddenFromScreenReaders()
        {
            IElement logo = context.Render<BeoLogo>().Find(kLogo);

            Assert.Multiple(() =>
            {
                Assert.That(logo.GetAttribute("aria-hidden"), Is.EqualTo("true"));
                Assert.That(logo.GetAttribute("focusable"), Is.EqualTo("false"));
                Assert.That(logo.GetAttribute("viewBox"), Is.EqualTo("0 0 32 32"));
            });
        }

        [Test]
        public void CssClass_IsAddedToTheClassOfTheLogo()
        {
            IElement plain = context.Render<BeoLogo>().Find(kLogo);
            IElement avatar = context.Render<BeoLogo>(parameters => parameters
                .Add(component => component.CssClass, "beo-logo-avatar me-2")).Find(kLogo);

            Assert.Multiple(() =>
            {
                Assert.That(plain.ClassList, Is.EquivalentTo(kPlainClasses));
                Assert.That(avatar.ClassList, Is.EquivalentTo(kAvatarClasses));
            });
        }

        [Test]
        public void Parts_TakeTheirColoursOnlyFromTheirClass()
        {
            List<IElement> shapes = [.. context.Render<BeoLogo>().FindAll(kShapes)];

            Assert.Multiple(() =>
            {
                Assert.That(shapes.Select(shape => shape.ClassList.Length), Is.All.EqualTo(1));
                Assert.That(shapes.Select(shape => shape.ClassName).Distinct(), Is.EquivalentTo(kParts));
                Assert.That(shapes.Where(shape => kColourAttributes.Any(shape.HasAttribute)), Is.Empty);
            });
        }

        [Test]
        public void Ring_HasTheShapeOfThePlumageAndLiesBelowIt()
        {
            IRenderedComponent<BeoLogo> logo = context.Render<BeoLogo>();
            string? ring = logo.Find(kRing).GetAttribute(kPathAttribute);

            Assert.Multiple(() =>
            {
                Assert.That(ring, Is.Not.Null.And.Not.Empty);
                Assert.That(logo.Find(kPlumage).GetAttribute(kPathAttribute), Is.EqualTo(ring));
                Assert.That(logo.Find(kLogo).FirstElementChild?.ClassName, Is.EqualTo("beo-outline"));
                Assert.That(logo.Find(kLogo).FirstElementChild?.NextElementSibling?.ClassName, Is.EqualTo("beo-plumage"));
            });
        }
    }
}
