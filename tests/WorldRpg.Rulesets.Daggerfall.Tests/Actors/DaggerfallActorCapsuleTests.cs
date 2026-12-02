using Rusty.Engine;
using WorldRpg.Rulesets.Daggerfall.Content;
using Xunit;

namespace WorldRpg.Rulesets.Daggerfall.Tests;

public sealed class DaggerfallActorCapsuleTests
{
    private static readonly CharacterShapeConfig Shared = new(1.8F, 1.1F, .3F, .02F, .01F);

    [Fact]
    public void A_small_body_walks_in_a_capsule_its_own_size()
    {
        CharacterShapeConfig rat = Assert.NotNull(DaggerfallActorCapsule.For(new DaggerfallActorBody(.12F, .4F, .35F), Shared));
        Assert.Equal((.12F, .35F), (rat.Radius, rat.StandingHeight));
        Assert.True(rat.CrouchedHeight < rat.StandingHeight);
        Assert.Equal((Shared.ContactSkin, Shared.ClearancePadding), (rat.ContactSkin, rat.ClearancePadding));
    }

    [Fact]
    public void A_large_body_keeps_the_shared_capsule_and_a_tall_thin_one_only_narrows()
    {
        Assert.Null(DaggerfallActorCapsule.For(new DaggerfallActorBody(.6F, .5F, 3.1F), Shared));
        CharacterShapeConfig bat = Assert.NotNull(DaggerfallActorCapsule.For(new DaggerfallActorBody(1.2F, .05F, 2.4F), Shared));
        Assert.Equal((.1F, 1.8F), (bat.Radius, bat.StandingHeight));
        Assert.Null(DaggerfallActorCapsule.For(null, Shared));
    }
}
