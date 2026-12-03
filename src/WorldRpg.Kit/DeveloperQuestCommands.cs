using Rusty.Engine.Debugging;

namespace WorldRpg.Kit;

/// <summary>Developer commands for the ruleset's quests: starting a named compiled quest as a questgiver's work.</summary>
public interface IDeveloperQuestCommands : IDebugCommandModule
{
    [DebugCommand("quest.start", Description = "Developer: start the compiled quest NAME (such as N0B21Y14) as work from the nearest person who offers work now, as their dialogue offers it and the player accepts it: the offer takes their site and faction, and it starts only if it can run. Answers the places it chose (region/index, and block-x/block-y/index of a building) for world.travel and world.enter.")]
    DebugCommandResult Start(string name);
}
