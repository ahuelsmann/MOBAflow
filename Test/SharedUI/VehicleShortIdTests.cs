// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Moba.SharedUI.Service;

[TestFixture]
internal static class VehicleShortIdTests
{
    private static readonly Guid Loco = Guid.Parse("3f2a9c0b-1d4e-4a7b-8c91-0a1b2c3d4e5f");

    [Test]
    public static void Format_ReturnsLastGuidBlockInUppercase()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(VehicleShortId.Format(Loco), Is.EqualTo("0A1B2C3D4E5F"));
            Assert.That(VehicleShortId.Format(Guid.Empty), Is.EqualTo("000000000000"));
        }
    }

    [TestCase("0a1b2c3d4e5f")]
    [TestCase("0A1B2C3D4E5F")]
    [TestCase("  0a1b2c3d4e5f  ")]
    [TestCase("3f2a9c0b-1d4e-4a7b-8c91-0a1b2c3d4e5f")]
    [TestCase("3F2A9C0B1D4E4A7B8C910A1B2C3D4E5F")]
    [TestCase("{3f2a9c0b-1d4e-4a7b-8c91-0a1b2c3d4e5f}")]
    [TestCase("0a1b")]
    [TestCase("0A1B2C3D")]
    public static void Matches_AcceptsFullGuidLastBlockAndPrefixCaseInsensitive(string query)
    {
        Assert.That(VehicleShortId.Matches(Loco, query), Is.True);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("0a1")]
    [TestCase("1b2c")]
    [TestCase("0a1b2c3d4e5f0")]
    [TestCase("3f2a9c0b-1d4e-4a7b-8c91-ffffffffffff")]
    [TestCase("Regional")]
    public static void Matches_RejectsEmptyShortOrForeignQueries(string? query)
    {
        Assert.That(VehicleShortId.Matches(Loco, query), Is.False);
    }
}
