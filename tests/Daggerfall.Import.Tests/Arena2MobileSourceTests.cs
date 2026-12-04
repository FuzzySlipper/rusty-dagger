using Daggerfall.Import.Arena2;
using Xunit;

namespace Daggerfall.Import.Tests;

public sealed class Arena2MobileSourceTests
{
    [Fact]
    public void KnownMobilePreservesClassicArchiveCorpseAndAttackSourceRecords()
    {
        Assert.True(MobileSourceMetadata.TryGet(new(0), out Arena2MobileSource? rat));

        Assert.Equal("Rat", rat.SourceName);
        Assert.Equal((ushort)255, rat.TextureArchive.Value);
        Assert.Equal(new Arena2MobileCorpseSource(new(401), 1), rat.Corpse);
        Assert.Equal(new sbyte[] { 0, 1, 2, -1, 3, 4, 5 }, rat.AttackSequence.PrimaryFrames);
        Assert.Empty(rat.AttackSequence.Alternates);

        Assert.True(MobileSourceMetadata.TryGet(new(138), out Arena2MobileSource? thief));
        Assert.Equal((ushort)484, thief.TextureArchive.Value);
        Assert.Equal(new byte[] { 33, 33 }, thief.AttackSequence.Alternates.Select(alternate => alternate.Chance));
        Assert.Contains((sbyte)-1, thief.AttackSequence.Alternates[1].Frames);
    }

    [Fact]
    public void KingLysandusSpectreTakesTheFirstFreeMonsterIdOverTheSpectralArchiveNoClassicMobileNames()
    {
        Assert.True(MobileSourceMetadata.TryGet(new(43), out Arena2MobileSource? lysandus));
        Assert.True(MobileSourceMetadata.TryGet(new(18), out Arena2MobileSource? ghost));
        Assert.Equal("Lysandus", lysandus.SourceName);
        Assert.Equal((ushort)473, lysandus.TextureArchive.Value);
        Assert.Equal(ghost.Corpse, lysandus.Corpse);
        Assert.Equal(ghost.AttackSequence.PrimaryFrames.ToArray(), lysandus.AttackSequence.PrimaryFrames.ToArray());
    }

    [Fact]
    public void MobileAnimationMetadataPreservesPreferredRestAndFlyingCadence()
    {
        Assert.True(MobileSourceMetadata.TryGet(new(0), out Arena2MobileSource? rat));
        Assert.Equal(Arena2MobileFrameGroup.RatIdle, rat.Animation.PreferredRestGroup);
        Assert.Null(rat.Animation.EffectiveFramesPerSecond(Arena2MobileFrameGroup.Move));
        Assert.Null(rat.Animation.EffectiveFramesPerSecond(Arena2MobileFrameGroup.Idle));

        Assert.True(MobileSourceMetadata.TryGet(new(1), out Arena2MobileSource? imp));
        Assert.True(MobileSourceMetadata.TryGet(new(3), out Arena2MobileSource? giantBat));
        foreach (Arena2MobileSource flying in new[] { imp, giantBat })
        {
            Assert.Equal(Arena2MobileFrameGroup.Move, flying.Animation.PreferredRestGroup);
            Assert.Equal(10F, flying.Animation.EffectiveFramesPerSecond(Arena2MobileFrameGroup.Move));
            Assert.Null(flying.Animation.EffectiveFramesPerSecond(Arena2MobileFrameGroup.Idle));
        }

        Assert.True(MobileSourceMetadata.TryGet(new(7), out Arena2MobileSource? orc));
        Assert.Equal(Arena2MobileFrameGroup.Idle, orc.Animation.PreferredRestGroup);
        Assert.Null(orc.Animation.EffectiveFramesPerSecond(Arena2MobileFrameGroup.Move));
        Assert.Null(orc.Animation.EffectiveFramesPerSecond(Arena2MobileFrameGroup.Idle));
    }

    [Fact]
    public void UnknownMobileIdRemainsAbsentFromTheSourceTable()
    {
        // Mobile 39 is the donor horse entry, explicitly outside the encounter corpus.
        Assert.False(MobileSourceMetadata.TryGet(new(39), out Arena2MobileSource? source));
        Assert.Null(source);
    }

    [Fact]
    public void RangedMobilesDeclareTheDonorRangedShootSequence()
    {
        // The donor's humanoid RangedAttack1Anims sequence; its marked frame launches the
        // missile rather than applying a damage beat.
        sbyte[] donorRanged = [3, 2, 0, 0, 0, -1, 1, 1, 2, 3];
        Assert.True(MobileSourceMetadata.TryGet(new(141), out Arena2MobileSource? archer));
        Assert.Equal(donorRanged, archer.RangedAttackFrames);
        Assert.True(MobileSourceMetadata.TryGet(new(138), out Arena2MobileSource? thief));
        Assert.Equal(donorRanged, thief.RangedAttackFrames);

        foreach (byte id in new byte[] { 0, 1, 3, 4, 7, 15 })
        {
            Assert.True(MobileSourceMetadata.TryGet(new(id), out Arena2MobileSource? mobile));
            Assert.Null(mobile.RangedAttackFrames);
        }
    }

    [Fact]
    public void RangedFrameGroupsPreserveTheDonorArchiveRecordRanges()
    {
        Arena2MobileFrameRecord[] ranged1 = MobileSourceMetadata.GetFrameRecords(Arena2MobileFrameGroup.RangedAttack1).ToArray();
        Assert.Equal(8, ranged1.Length);
        Assert.Equal(new Arena2MobileFrameRecord(20, false), ranged1[0]);
        Assert.Equal(new Arena2MobileFrameRecord(24, false), ranged1[4]);
        Assert.Equal(new Arena2MobileFrameRecord(23, true), ranged1[5]);

        Arena2MobileFrameRecord[] ranged2 = MobileSourceMetadata.GetFrameRecords(Arena2MobileFrameGroup.RangedAttack2).ToArray();
        Assert.Equal(8, ranged2.Length);
        Assert.Equal(new Arena2MobileFrameRecord(25, false), ranged2[0]);
        Assert.Equal(new Arena2MobileFrameRecord(29, false), ranged2[4]);
        Assert.Equal(new Arena2MobileFrameRecord(28, true), ranged2[5]);
    }

    [Fact]
    public void SourceFrameGroupsPreserveEightSectorRecordAndMirrorLayout()
    {
        Assert.Equal(
            [
                new Arena2MobileFrameRecord(0, false),
                new Arena2MobileFrameRecord(1, false),
                new Arena2MobileFrameRecord(2, false),
                new Arena2MobileFrameRecord(3, false),
                new Arena2MobileFrameRecord(4, false),
                new Arena2MobileFrameRecord(3, true),
                new Arena2MobileFrameRecord(2, true),
                new Arena2MobileFrameRecord(1, true),
            ],
            MobileSourceMetadata.GetFrameRecords(Arena2MobileFrameGroup.Move).ToArray());

        Assert.Equal(new Arena2MobileFrameRecord(16, true), MobileSourceMetadata.GetFrameRecords(Arena2MobileFrameGroup.RatIdle)[1]);
        Assert.Equal(new Arena2MobileFrameRecord(17, false), MobileSourceMetadata.GetFrameRecords(Arena2MobileFrameGroup.RatIdle)[6]);
        Assert.Throws<ArgumentOutOfRangeException>(() => MobileSourceMetadata.GetFrameRecords((Arena2MobileFrameGroup)99));
    }

    [Fact]
    public void SpectralMobilesSwapOnlyTheSideRecordMirroringOfMoveAndAttack()
    {
        bool[] spectralMirroring = [false, false, true, false, false, true, false, true];
        foreach (byte id in new byte[] { 18, 23, 43 })
        {
            Assert.True(MobileSourceMetadata.TryGet(new(id), out Arena2MobileSource? spectral));
            Arena2MobileFrameRecord[] move = MobileSourceMetadata.GetFrameRecords(spectral, Arena2MobileFrameGroup.Move).ToArray();
            Assert.Equal(new ushort[] { 0, 1, 2, 3, 4, 3, 2, 1 }, move.Select(record => record.Record));
            Assert.Equal(spectralMirroring, move.Select(record => record.IsHorizontallyMirrored));
            Arena2MobileFrameRecord[] attack = MobileSourceMetadata.GetFrameRecords(spectral, Arena2MobileFrameGroup.PrimaryAttack).ToArray();
            Assert.Equal(new ushort[] { 5, 6, 7, 8, 9, 8, 7, 6 }, attack.Select(record => record.Record));
            Assert.Equal(spectralMirroring, attack.Select(record => record.IsHorizontallyMirrored));
            Assert.Equal(
                MobileSourceMetadata.GetFrameRecords(Arena2MobileFrameGroup.Hurt).ToArray(),
                MobileSourceMetadata.GetFrameRecords(spectral, Arena2MobileFrameGroup.Hurt).ToArray());
        }

        Assert.True(MobileSourceMetadata.TryGet(new(7), out Arena2MobileSource? orc));
        Assert.Equal(
            MobileSourceMetadata.GetFrameRecords(Arena2MobileFrameGroup.Move).ToArray(),
            MobileSourceMetadata.GetFrameRecords(orc, Arena2MobileFrameGroup.Move).ToArray());
    }

    [Fact]
    public void SourceRecordWorldSizeUsesTheDfuScaleFormulaWithoutPresentationWork()
    {
        Assert.Equal(new Arena2RecordWorldSize(1.6F, 1.6F), MobileSourceMetadata.GetRecordWorldSize(64, 64, 0, 0));
        Assert.Equal(new Arena2RecordWorldSize(3.2F, 1.6F), MobileSourceMetadata.GetRecordWorldSize(64, 64, 256, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => MobileSourceMetadata.GetRecordWorldSize(-1, 64, 0, 0));
    }
}
