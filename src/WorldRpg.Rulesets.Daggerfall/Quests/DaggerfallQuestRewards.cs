using System.Text.Json;
using WorldRpg.Rulesets.Daggerfall.Content;
using WorldRpg.Rulesets.Daggerfall.World;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallQuestRewardTuning(int MinimumDeliveryHour, int MaximumDeliveryHour, int MinimumDelaySeconds, int MaximumDelaySeconds)
{
    internal DaggerfallQuestRewardTuning Validate() => MinimumDeliveryHour is >= 0 and <= 23 && MaximumDeliveryHour >= MinimumDeliveryHour
        && MaximumDeliveryHour <= 23 && MinimumDelaySeconds >= 0 && MaximumDelaySeconds >= MinimumDelaySeconds && MaximumDelaySeconds <= int.MaxValue / 10
        ? this : throw new ArgumentException("Quest reward delivery tuning requires ordered hours and bounded nonnegative delays.");

    internal static DaggerfallQuestRewardTuning Read(JsonElement section) => new DaggerfallQuestRewardTuning(
        section.GetProperty("minimumDeliveryHour").GetInt32(),
        section.GetProperty("maximumDeliveryHour").GetInt32(),
        section.GetProperty("minimumDelaySeconds").GetInt32(),
        section.GetProperty("maximumDelaySeconds").GetInt32()).Validate();
}

internal sealed record DaggerfallQuestRewardState(bool WaitingForTown, double DelaySeconds, long? GroundContainer = null,
    ulong? DeliveryId = null, bool LootOpened = false);

internal sealed partial class DaggerfallQuestInstances
{
    private Func<DaggerfallQuestRuntimeInstance, string, long?>? _offerQuestReward;
    private Func<long?, bool>? _presentQuestReward;
    private DaggerfallQuestRewardTuning? _rewardTuning;
    internal void BindRewards(Func<DaggerfallQuestRuntimeInstance, string, long?> offer, Func<long?, bool> present, DaggerfallQuestRewardTuning tuning)
    { _offerQuestReward = offer; _presentQuestReward = present; _rewardTuning = tuning.Validate(); }

    private bool GivePc(DaggerfallQuestRuntimeInstance instance, DaggerfallQuestTaskOperation operation,
        DaggerfallQuestReceiptHolder holder, int ordinal, DaggerfallCalendar calendar, double elapsedSeconds)
    {
        string item = operation.Targets[0];
        if (item != "nothing" && !instance.Resources.Any(resource => resource.Symbol == item && resource.SelectedItem is not null))
            throw new NotSupportedException($"Reward '{item}' is not an admitted selected Item.");
        int? message = null;
        if (operation.Step == 1)
        {
            if (!Messages.TryResolveMessage(instance, operation.MessageId, operation.MessageAlias, out int resolved, out var diagnostic))
                throw new NotSupportedException(diagnostic);
            message = resolved;
        }
        var state = holder.OperationState[0].Reward ?? new(false, 0);
        if (operation.Step is 1 or 2)
        {
            var tuning = _rewardTuning ?? throw new InvalidOperationException("No quest delivery tuning is composed.");
            var location = (_worldRead ?? throw new InvalidOperationException("Quest delivery requires the admitted location."))();
            bool eligible = location.Profile.ProfileKind == DaggerfallWorldProfileKind.Exterior && calendar.Hour >= tuning.MinimumDeliveryHour && calendar.Hour <= tuning.MaximumDeliveryHour
                && location.ExteriorLocation?.Kind is DaggerfallSiteKind.TownCity or DaggerfallSiteKind.TownHamlet or DaggerfallSiteKind.TownVillage
                    or DaggerfallSiteKind.HomeFarms or DaggerfallSiteKind.HomeWealthy or DaggerfallSiteKind.Tavern or DaggerfallSiteKind.ReligionTemple;
            if (!eligible)
            { holder.OperationState[0] = holder.OperationState[0] with { Reward = state with { WaitingForTown = true, DelaySeconds = 0 } }; return false; }
            if (state.WaitingForTown)
            {
                double delay = _random.DrawKeyed(new(0, "daggerfall.quest.delivery", instance.InstanceId + "/" + holder.Symbol + "/" + ordinal, tuning.MinimumDelaySeconds * 10, tuning.MaximumDelaySeconds * 10)).Value / 10d;
                state = state with { WaitingForTown = false, DelaySeconds = delay };
            }
            if (state.DelaySeconds > 0)
            {
                state = state with { DelaySeconds = Math.Max(0, state.DelaySeconds - elapsedSeconds) };
                holder.OperationState[0] = holder.OperationState[0] with { Reward = state };
                if (state.DelaySeconds > 0) return false;
            }
            var result = Items.Get(instance, item);
            if (result == DaggerfallQuestItemResult.Unavailable) throw new NotSupportedException($"Quest delivery item '{item}' is unavailable.");
            if (message is { } notify) Messages.Letter(instance, notify);
        }
        else
        {
            long? ground = item == "nothing" ? null : (_offerQuestReward ?? throw new InvalidOperationException("No canonical quest reward inventory owner is composed."))(instance, item);
            if (item != "nothing" && ground is null) return false;
            instance.Succeeded = true;
            bool popup = Messages.TryPopup(instance, 1004);
            ulong? delivery = popup ? Messages.Deliveries.Last().Id : null;
            state = state with { GroundContainer = ground, DeliveryId = delivery, LootOpened = ground is null || !popup };
            (_presentQuestReward ?? throw new InvalidOperationException("No reward presentation owner is composed."))(popup ? null : ground);
        }
        holder.OperationState[0] = holder.OperationState[0] with { Reward = state, UnavailableReason = null };
        return true;
    }

    internal bool DismissRewardMessage(string instanceId, string entryId)
    {
        var delivery = Messages.Deliveries.FirstOrDefault(value => value.InstanceId == instanceId && value.EntryId == entryId);
        if (delivery is null) return false;
        if (_instances.TryGetValue(instanceId, out var instance))
            foreach (string key in instance.Receipts.Keys.ToArray())
            {
                var receipt = instance.Receipts[key];
                if (receipt.Reward is { LootOpened: false, GroundContainer: { } ground } reward && reward.DeliveryId == delivery.Id)
                {
                    if (!(_presentQuestReward ?? throw new InvalidOperationException("No reward presentation owner is composed."))(ground)) return false;
                    instance.SetReceipt(key, receipt with { Reward = reward with { LootOpened = true } });
                }
            }
        return Messages.Dismiss(instanceId, entryId);
    }
}
