using System;
using System.Collections.Generic;
using Xunit;

namespace Asv.Sdr.Test
{
    public class BdsFactoryTests
    {
        [Theory]
        [InlineData(16, 0x30)]
        [InlineData(20, 0x10)]
        [InlineData(20, 0x20)]
        [InlineData(20, 0x30)]
        [InlineData(21, 0x10)]
        [InlineData(21, 0x20)]
        [InlineData(21, 0x30)]
        public void Deserialize_ZeroRequestedBdsWithCode_PreservesRawField(int format, int bdsCode)
        {
            BdsBase requested = bdsCode switch
            {
                0x10 => new Bds10(),
                0x20 => new Bds20(),
                0x30 => new Bds30(),
                _ => throw new ArgumentOutOfRangeException(nameof(bdsCode))
            };

            var received = DeserializeReply(format, requested);

            var field = Assert.IsType<BdsAny>(received.Bds);
            Assert.Equal(0, field.DataSelector);
            Assert.Equal(new byte[7], field.Data);
        }

        [Theory]
        [InlineData(20, 0x17)]
        [InlineData(20, 0x18)]
        [InlineData(20, 0x19)]
        [InlineData(20, 0x1A)]
        [InlineData(20, 0x1B)]
        [InlineData(20, 0x1C)]
        [InlineData(20, 0x40)]
        [InlineData(20, 0x50)]
        [InlineData(20, 0x60)]
        [InlineData(20, 0x61)]
        [InlineData(21, 0x17)]
        [InlineData(21, 0x18)]
        [InlineData(21, 0x19)]
        [InlineData(21, 0x1A)]
        [InlineData(21, 0x1B)]
        [InlineData(21, 0x1C)]
        [InlineData(21, 0x40)]
        [InlineData(21, 0x50)]
        [InlineData(21, 0x60)]
        [InlineData(21, 0x61)]
        public void Deserialize_ZeroRequestedBdsWithoutCode_UpdatesRequestedRegister(int format, byte dataSelector)
        {
            BdsBase requested = dataSelector switch
            {
                0x17 => new Bds17(),
                0x18 => new Bds18(),
                0x19 => new Bds19(),
                0x1A => new Bds1A(),
                0x1B => new Bds1B(),
                0x1C => new Bds1C(),
                0x40 => new Bds40(),
                0x50 => new Bds50(),
                0x60 => new Bds60(),
                0x61 => new BdsAny(6, 1),
                _ => throw new ArgumentOutOfRangeException(nameof(dataSelector))
            };

            // Seed the first capability or availability bit before reading the zero payload.
            ReadOnlySpan<byte> initialPayload = new byte[] { 0x80, 0, 0, 0, 0, 0, 0 };
            requested.Deserialize(ref initialPayload);

            var received = DeserializeReply(format, requested);

            Assert.Same(requested, received.Bds);
            Assert.Equal(dataSelector, requested.DataSelector);
            switch (requested)
            {
                case Bds17 commonCapabilities:
                    Assert.Empty(commonCapabilities.Gicbs);
                    break;
                case SpecificServicesGicbCapabilityReport specificCapabilities:
                    Assert.Empty(specificCapabilities.Gicbs);
                    break;
                case Bds40 verticalIntent:
                    Assert.False(verticalIntent.HasMcpFcuSelectedAltitude);
                    break;
                case Bds50 trackAndTurn:
                    Assert.False(trackAndTurn.HasRollAngle);
                    break;
                case Bds60 headingAndSpeed:
                    Assert.False(headingAndSpeed.HasMagneticHeading);
                    break;
                case BdsAny raw:
                    Assert.Equal(new byte[7], raw.Data);
                    break;
            }
        }

        [Fact]
        public void Deserialize_NonzeroRequestedBdsWithCode_UpdatesRequestedRegister()
        {
            var requested = new Bds30 { Ara = 1 };
            var received = DeserializeReply(20, requested, new Bds30());

            Assert.Same(requested, received.Bds);
            Assert.Equal(0, requested.Ara);
        }

        [Fact]
        public void Deserialize_NonzeroPayloadWithZeroFirstByte_UsesFactoryFallback()
        {
            var payload = new BdsAny(0, 0) { Data = { [6] = 0x05 } };
            var received = DeserializeReply(21, new Bds30(), payload);

            var register = Assert.IsType<Bds40>(received.Bds);
            Assert.True(register.HasTargetAltitudeSource);
            Assert.Equal(Bds40.AltitudeSourceEnum.Aircraft, register.TargetAltitudeSource);
        }

        [Fact]
        public void GetBds_Bds50RejectedAfterDeserialization_ReturnsOnlyBds60()
        {
            var bytes = Convert.FromHexString("E519F331602401");
            ReadOnlySpan<byte> buffer = bytes;

            var result = BdsFactory.GetBds(ref buffer);

            Assert.Collection(result, candidate => Assert.IsType<Bds60>(candidate));
            Assert.Equal(0, buffer.Length);
        }

        [Fact]
        public void GetBds_Bds50AndBds60ArePlausible_ReturnsBothCandidates()
        {
            var bytes = Convert.FromHexString("FFFB23286004A7");
            ReadOnlySpan<byte> buffer = bytes;

            var result = BdsFactory.GetBds(ref buffer);

            Assert.Collection(
                result,
                candidate => Assert.IsType<Bds50>(candidate),
                candidate => Assert.IsType<Bds60>(candidate)
            );
            Assert.Equal(0, buffer.Length);
        }

        [Fact]
        public void SelectCandidate_BaseImplementation_ReturnsFirstCandidate()
        {
            var first = new Bds60();
            var candidates = new List<BdsBase> { first, new Bds50() };
            var sut = new ModeSDF21Probe();

            var result = sut.Select(candidates);

            Assert.Same(first, result);
        }

        [Fact]
        public void SelectCandidate_Df20Bds60MatchesAltitude_ReturnsBds60()
        {
            var candidates = GetAmbiguousCandidates();
            var sut = new ModeSDF20Probe { Altitude = 3000.0 / 3.28084 };

            var result = sut.Select(candidates);

            Assert.IsType<Bds60>(result);
        }

        [Fact]
        public void SelectCandidate_Df20Bds60DoesNotMatchAltitude_ReturnsBds50()
        {
            var candidates = GetAmbiguousCandidates();
            var sut = new ModeSDF20Probe { Altitude = 14000.0 / 3.28084 };

            var result = sut.Select(candidates);

            Assert.IsType<Bds50>(result);
        }

        [Fact]
        public void SelectCandidate_Df16Bds60MatchesAltitude_ReturnsBds60()
        {
            var candidates = GetAmbiguousCandidates();
            var sut = new ModeSDF16Probe { Altitude = 3000.0 / 3.28084 };

            var result = sut.Select(candidates);

            Assert.IsType<Bds60>(result);
        }

        private static ModeSDFormatBase DeserializeReply(int format, BdsBase requested, BdsBase? payload = null)
        {
            const uint icao = 0x123456;
            var transmitted = CreateReply(format);
            transmitted.IcaoAddress = icao;
            transmitted.Bds = payload;
            var frame = new byte[transmitted.GetByteSize()];
            Span<byte> output = frame;
            transmitted.Serialize(ref output);

            var received = CreateReply(format);
            received.Bds = requested;
            ReadOnlySpan<byte> input = frame;
            received.Deserialize(ref input);

            Assert.Equal(icao, received.IcaoAddress);
            Assert.Equal(0, input.Length);
            return received;
        }

        private static ModeSDFormatBase CreateReply(int format)
        {
            return format switch
            {
                16 => new ModeSDF16(),
                20 => new ModeSDF20(),
                21 => new ModeSDF21(),
                _ => throw new ArgumentOutOfRangeException(nameof(format))
            };
        }

        private static List<BdsBase> GetAmbiguousCandidates()
        {
            var bytes = Convert.FromHexString("FFFB23286004A7");
            ReadOnlySpan<byte> buffer = bytes;
            return BdsFactory.GetBds(ref buffer);
        }

        private sealed class ModeSDF21Probe : ModeSDF21
        {
            public BdsBase Select(List<BdsBase> candidates)
            {
                return SelectCandidate(candidates);
            }
        }

        private sealed class ModeSDF20Probe : ModeSDF20
        {
            public BdsBase Select(List<BdsBase> candidates)
            {
                return SelectCandidate(candidates);
            }
        }

        private sealed class ModeSDF16Probe : ModeSDF16
        {
            public BdsBase Select(List<BdsBase> candidates)
            {
                return SelectCandidate(candidates);
            }
        }
    }
}
