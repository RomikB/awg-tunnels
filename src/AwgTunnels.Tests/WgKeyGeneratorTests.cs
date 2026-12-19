using AwgTunnels.Core.Services;
using Xunit;

namespace AwgTunnels.Tests;

public sealed class WgKeyGeneratorTests
{
    // RFC 7748 Section 6.1 test vectors
    [Fact]
    public void ScalarMult_MatchesRfc7748Section61TestVectors()
    {
        var alicePriv = Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        var bobPriv = Convert.FromHexString("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
        var basePoint = Convert.FromHexString("0900000000000000000000000000000000000000000000000000000000000000");

        var expectedAlicePub = "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a";
        var expectedBobPub = "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f";
        var expectedShared = "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742";

        var alicePub = WgKeyGenerator.ScalarMult(alicePriv, basePoint);
        var bobPub = WgKeyGenerator.ScalarMult(bobPriv, basePoint);
        var sharedAlice = WgKeyGenerator.ScalarMult(alicePriv, bobPub);
        var sharedBob = WgKeyGenerator.ScalarMult(bobPriv, alicePub);

        Assert.Equal(expectedAlicePub, Convert.ToHexStringLower(alicePub));
        Assert.Equal(expectedBobPub, Convert.ToHexStringLower(bobPub));
        Assert.Equal(expectedShared, Convert.ToHexStringLower(sharedAlice));
        Assert.Equal(expectedShared, Convert.ToHexStringLower(sharedBob));
    }

    [Fact]
    public void GenerateKeyPair_ProducesValidBase64KeysAndMatchesDerive()
    {
        var (priv, pub) = WgKeyGenerator.GenerateKeyPair();

        Assert.Equal(32, Convert.FromBase64String(priv).Length);
        Assert.Equal(32, Convert.FromBase64String(pub).Length);
        Assert.Equal(pub, WgKeyGenerator.DerivePublicKey(priv));
    }
}
