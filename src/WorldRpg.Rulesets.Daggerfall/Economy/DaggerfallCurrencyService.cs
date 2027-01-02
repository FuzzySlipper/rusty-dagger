using Rusty.Engine.Mechanics;
using Rusty.Engine.Entities;
using RustyWorlds.Trading;
using WorldRpg.Kit.Inventory;
using WorldRpg.Kit.World;
using WorldRpg.Rulesets.Daggerfall.Content;

namespace WorldRpg.Rulesets.Daggerfall;

internal sealed record DaggerfallCurrencyTotals(ulong Gold, ulong LettersOfCredit, ulong AccountGold);
internal sealed record DaggerfallCurrencySave(ulong AccountGold, ulong NextGoldStack)
{
    internal DaggerfallCurrencySave Validate()
    {
        if (NextGoldStack == 0) throw new ArgumentOutOfRangeException(nameof(NextGoldStack));
        return this;
    }
}

/// <summary>
/// Currency is inventory-backed: gold remains a fungible Engine stack and each letter of credit is
/// a unique Engine item whose metadata carries its redeemable value. Coin denominations and payment
/// counting run through Rusty Worlds <see cref="Money"/> (DEC-14). Only the bank balance is an
/// account value; no parallel coin or letter quantity is retained here.
/// </summary>
internal sealed class DaggerfallCurrencyService
{
    private const string GoldItem = "gold-piece";
    private const string GoldTemplateItem = "template-276";
    private const string LetterItem = "template-275";
    private const ulong MinimumLetter = 100;

    /// <summary>Daggerfall's gold coin currency modelled in Rusty Worlds <see cref="Money"/>.</summary>
    internal static Money GoldMoney { get; } = new(new Coin(ItemDefinitionId.Parse(GoldItem), 1UL));

    /// <summary>Evaluates whether <paramref name="availableGold"/> covers <paramref name="price"/> through Worlds <see cref="Money.Count"/>.</summary>
    internal static long[]? CountGoldPayment(ulong price, ulong availableGold, out Unpaid why) =>
        GoldMoney.Count(price, [availableGold], [0UL], out why);
    private readonly DaggerfallDefinitions _definitions;
    private readonly MechanicsInventoryCoordinator _inventory;
    private readonly DaggerfallItemInstances _instances;
    private readonly DaggerfallEncumbrancePolicy _encumbrance;
    private readonly DaggerfallUniqueItemAllocator _unique;
    private readonly DaggerfallContainers _containers;
    private ulong _accountGold;
    private ulong _nextGoldStack = 1;

    internal DaggerfallCurrencyService(DaggerfallDefinitions definitions, MechanicsInventoryCoordinator inventory,
        DaggerfallItemInstances instances, DaggerfallEncumbrancePolicy encumbrance, DaggerfallUniqueItemAllocator unique,
        DaggerfallContainers containers, DaggerfallCurrencySave? restored = null)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        _encumbrance = encumbrance ?? throw new ArgumentNullException(nameof(encumbrance));
        _unique = unique ?? throw new ArgumentNullException(nameof(unique));
        _containers = containers ?? throw new ArgumentNullException(nameof(containers));
        if (restored is { } save)
        {
            save.Validate();
            _accountGold = save.AccountGold;
            _nextGoldStack = save.NextGoldStack;
        }
    }

    private EntityId Player => _inventory.Component.Owner;

    internal DaggerfallCurrencyTotals Read()
    {
        InventoryView carried = _inventory.Read();
        ulong letters = 0;
        foreach (Rusty.Engine.Mechanics.UniqueInventoryItem item in carried.UniqueItems)
            if (item.Definition.Value == LetterItem) letters = checked(letters + LetterValue(item));
        return new(GoldIn(carried), letters, _accountGold);
    }

    /// <summary>The coins a holder has.</summary>
    internal ulong GoldIn(InventoryView contents) => Gold(contents).Aggregate(0UL, (total, stack) => checked(total + stack.Quantity));

    internal DaggerfallCurrencySave Capture() => new(_accountGold, _nextGoldStack);

    /// <summary>Settles a loan/property credit directly in the existing account ledger.</summary>
    internal bool TryCreditAccount(ulong amount)
    {
        if (amount == 0 || amount > ulong.MaxValue - _accountGold) return false;
        _accountGold += amount;
        return true;
    }

    /// <summary>Settles a loan/property debit directly in the existing account ledger.</summary>
    internal bool TryDebitAccount(ulong amount)
    {
        if (amount == 0 || amount > _accountGold) return false;
        _accountGold -= amount;
        return true;
    }

    /// <summary>
    /// Pays carried gold, and does what it pays for in the same edit. False when the player carries too little. Throws when
    /// what it pays for is refused. Either way nothing changes.
    /// </summary>
    internal bool TrySpendGold(ulong amount, Action<DaggerfallContainerEdit>? purchase = null)
    {
        if (amount == 0 && purchase is null) return true;
        using DaggerfallContainerEdit edit = _containers.Edit();
        if (SpendGold(edit, Player, amount) != 0) return false;
        purchase?.Invoke(edit);
        if (!edit.Publish()) throw new InvalidOperationException($"What the gold pays for was refused: {edit.Refusal}.");
        return true;
    }

    /// <summary>
    /// Gives the player gold, and takes what it pays for in the same edit. Throws, and nothing changes, when that is refused.
    /// False when the save has no number left for another stack of coins.
    /// </summary>
    internal bool TryReceiveGold(ulong amount, Action<DaggerfallContainerEdit>? sale = null)
    {
        if (PrepareGoldGrant(amount) is not { } coins) return false;
        using DaggerfallContainerEdit edit = _containers.Edit();
        sale?.Invoke(edit);
        foreach (DaggerfallNewItem stack in coins.Stacks) edit.Add(Player, stack, join: true);
        if (!edit.Publish()) throw new InvalidOperationException($"What the gold pays for was refused: {edit.Refusal}.");
        _nextGoldStack = coins.NextSequence;
        return true;
    }

    /// <summary>Spends carried currency in the donor's gold-if-sufficient, otherwise letter-first order.</summary>
    internal bool TrySpendCarried(ulong amount) => TrySpendCarried(amount, 0);

    /// <summary>Reserves the coin-only portion, then settles the remainder with ordinary carried currency.</summary>
    internal bool TrySpendCarried(ulong amount, ulong minimumGold)
    {
        if (amount == 0 || minimumGold > amount) return false;
        DaggerfallCurrencyTotals funds = Read();
        if (funds.Gold < minimumGold) return false;
        if (funds.Gold >= amount) return TrySpendGold(amount);
        if (funds.LettersOfCredit < amount - funds.Gold) return false;

        ulong remaining = amount - minimumGold;
        var letters = _inventory.Read().UniqueItems
            .Where(item => item.Definition.Value == LetterItem)
            .OrderBy(item => _inventory.GetDurableItemId(item.Entity).Value)
            .Select(item => (Item: item, Id: _inventory.GetDurableItemId(item.Entity).Value,
                Metadata: _instances.RequireUnique(_inventory.GetDurableItemId(item.Entity).Value)))
            .ToArray();
        if (letters.Any(letter => letter.Metadata.Owner != DaggerfallItemOwner.Player
            || letter.Metadata.CreditValue is not > 0)) return false;
        using DaggerfallContainerEdit edit = _containers.Edit();
        List<DurableIdentityReference> spent = [];
        (ulong Id, DaggerfallItemInstanceMetadata Metadata)? partial = null;
        foreach (var (item, id, metadata) in letters)
        {
            if (remaining == 0) break;
            ulong value = metadata.CreditValue!.Value;
            if (remaining < value)
            {
                partial = (id, metadata with { CreditValue = value - remaining });
                remaining = 0;
            }
            else
            {
                spent.Add(edit.Destroy(item.Entity));
                remaining -= value;
            }
        }
        if (SpendGold(edit, Player, checked(remaining + minimumGold)) != 0 || !edit.Publish()) return false;
        foreach (DurableIdentityReference letter in spent) _unique.Remove(letter);
        if (partial is { } adjusted) _instances.ReplaceUnique(adjusted.Id, adjusted.Metadata);
        return true;
    }

    internal bool ReceiveGold(ulong amount) => amount != 0 && TryReceiveGold(amount);

    /// <summary>Puts gold in the account in one edit: what the player carries first, then the wagon's when one is given.</summary>
    internal bool DepositGold(ulong amount, EntityId? wagon = null)
    {
        if (amount == 0 || ulong.MaxValue - _accountGold < amount) return false;
        using DaggerfallContainerEdit edit = _containers.Edit();
        ulong missing = SpendGold(edit, Player, amount);
        if (wagon is { } hold) missing = SpendGold(edit, hold, missing);
        if (missing != 0 || !edit.Publish()) return false;
        _accountGold = checked(_accountGold + amount);
        return true;
    }

    internal bool WithdrawGold(ulong amount)
    {
        if (_accountGold < amount || !_encumbrance.CanCarry(_definitions.RequireItem(new DaggerfallItemId(GoldItem)), amount)
            || !ReceiveGold(amount)) return false;
        _accountGold -= amount;
        return true;
    }

    internal bool DepositLetters()
    {
        (Rusty.Engine.Mechanics.UniqueInventoryItem Item, ulong Value)[] letters = _inventory.Read().UniqueItems
            .Where(item => item.Definition.Value == LetterItem)
            .Select(item => (item, LetterValue(item)))
            .ToArray();
        if (letters.Length == 0) return false;
        ulong value = checked(letters.Aggregate(0UL, (total, letter) => checked(total + letter.Value)));
        if (value == 0 || ulong.MaxValue - _accountGold < value) return false;
        using DaggerfallContainerEdit edit = _containers.Edit();
        DurableIdentityReference[] redeemed = [.. letters.Select(letter => edit.Destroy(letter.Item.Entity))];
        if (!edit.Publish()) return false;
        foreach (DurableIdentityReference letter in redeemed) _unique.Remove(letter);
        _accountGold = checked(_accountGold + value);
        return true;
    }

    internal bool WithdrawLetter(ulong amount)
    {
        // Donor BankManager refuses a LOC below 100 and charges a truncated 1% commission.
        if (amount < MinimumLetter) return false;
        if (amount > ulong.MaxValue - (amount / 100)) return false;
        ulong debit = amount + (amount / 100);
        DaggerfallItemDefinition letter = _definitions.RequireItem(new DaggerfallItemId(LetterItem));
        if (_accountGold < debit || !_encumbrance.CanCarry(letter, 1)) return false;
        DurableIdentityReference identity = _unique.AllocateReference();
        _containers.Add(Player, [new DaggerfallNewItem(DaggerfallItemInstanceMetadata.Default(letter, DaggerfallItemOwner.Player, amount), identity)]);
        _accountGold -= debit;
        return true;
    }

    /// <summary>Uses up a holder's coins, in the order of its stacks' ids, and returns how many more were wanted.</summary>
    private ulong SpendGold(DaggerfallContainerEdit edit, EntityId holder, ulong amount)
    {
        foreach (InventoryStack stack in Gold(_containers.Read(holder)))
        {
            if (amount == 0) break;
            ulong spent = Math.Min(amount, stack.Quantity);
            edit.UseStack(holder, stack, spent);
            amount -= spent;
        }
        return amount;
    }

    private IEnumerable<InventoryStack> Gold(InventoryView contents) =>
        contents.Stacks.Where(IsGold).OrderBy(stack => stack.Id.Value, StringComparer.Ordinal);

    private bool IsGold(InventoryStack stack) => DaggerfallEncumbrancePolicy.IsGold(Definition(stack));
    private DaggerfallItemDefinition Definition(InventoryStack stack) => _definitions.RequireItem(new DaggerfallItemId(stack.Definition.Value));
    private ulong LetterValue(Rusty.Engine.Mechanics.UniqueInventoryItem item)
    {
        ulong identity = _inventory.GetDurableItemId(item.Entity).Value;
        return _instances.RequireUnique(identity).CreditValue
            ?? throw new InvalidOperationException($"Letter of credit '{identity}' has no redeemable amount.");
    }

    /// <summary>
    /// The coins to add for an amount: on top of the stacks the player has while they take more, then in new ones. Null when
    /// there is no number left for a new stack.
    /// </summary>
    private (IReadOnlyList<DaggerfallNewItem> Stacks, ulong NextSequence)? PrepareGoldGrant(ulong amount)
    {
        InventoryStack[] held = [.. Gold(_inventory.Read())];
        List<DaggerfallNewItem> coins = [];
        ulong remaining = amount, next = _nextGoldStack;
        foreach (InventoryStack stack in held)
        {
            ulong more = Math.Min(remaining, Definition(stack).MaximumQuantity - stack.Quantity);
            if (more != 0) coins.Add(new(_instances.RequireStack(DaggerfallItemOwner.Player, stack.Id), stack.Id, more));
            remaining -= more;
        }

        DaggerfallItemDefinition gold = held.Length != 0 ? Definition(held[0]) : _definitions.RequireItem(new DaggerfallItemId(GoldTemplateItem));
        HashSet<string> existing = _inventory.Read().Stacks.Select(stack => stack.Id.Value).ToHashSet(StringComparer.Ordinal);
        while (remaining != 0)
        {
            // Keep a positive representable successor in the save state. If a collision advances
            // to UInt64.MaxValue, no candidate can safely be committed in this operation.
            if (next == ulong.MaxValue) return null;
            InventoryStackId candidate = InventoryStackId.Parse($"daggerfall.currency.gold.{next}");
            next++;
            if (!existing.Add(candidate.Value)) continue;
            ulong stacked = Math.Min(remaining, gold.MaximumQuantity);
            coins.Add(new(DaggerfallItemInstanceMetadata.Default(gold, DaggerfallItemOwner.Player), candidate, stacked));
            remaining -= stacked;
        }
        return (coins, next);
    }
}
