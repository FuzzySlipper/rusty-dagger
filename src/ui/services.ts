import type { ConfirmQuestion } from './confirm.js';
import { renderItemMaker, renderPotionMaker, renderSpellMaker, renderSummoning } from './crafting.js';
import { button, type Send } from './host.js';
import { FOCUSABLE } from './navigation.js';
import type { DaggerHud, DialogueProjection, MerchantItemProjection, MerchantProjection, RetainerItemProjection, RetainerProjection, SpellbookProjection } from './projection.js';
import type { Encumbrance } from './inventory.js';
import { redraw } from './redraw.js';
import { renderSpellSales, spellAction } from './spells.js';
import { formatNumber, mountTransfer, type TransferRow, type TransferSideName } from './transfer.js';

/**
 * Non-talk NPC service screens (trade, retainer gear, skill training, tavern food and drink,
 * spells for sale, item/potion/spell making, and Daedric summoning). Conversational topics and
 * quest offers are owned by `worlds-talk.ts` (`RustyWorlds.Presentation.TalkPage`); selecting a
 * service there opens this dialog directly on that service page, and Back returns to Worlds Talk.
 */
export interface NpcServices {
  readonly window: HTMLDialogElement;
  readonly summoningOffer: HTMLDialogElement;
  /** End the conversation, as its close button does. */
  close(): void;
  /** Escape or Back: return to Worlds Talk when activeService is shown, otherwise end the conversation. */
  back(): void;
  /** The shoulder buttons: step between the non-talk services offered by this person. */
  panel(direction: -1 | 1): void;
  /** The control the shown service page opens on. */
  initialFocus(): HTMLElement | null;
  update(value: DaggerHud, suppressed: boolean, spellbook: SpellbookProjection | null): void;
}

const CHOOSER = 'services';

export function mountServices(shell: HTMLElement, send: Send, ask: (question: ConfirmQuestion) => void): NpcServices {
  const window_ = shell.querySelector<HTMLDialogElement>('.dagger-dialogue')!;
  const target = shell.querySelector<HTMLElement>('.dagger-dialogue-target')!;
  const trainingSummary = shell.querySelector<HTMLElement>('.dagger-dialogue-training-summary')!;
  const trainingSkills = shell.querySelector<HTMLElement>('.dagger-dialogue-training-skills')!;
  const tavernRoot = shell.querySelector<HTMLElement>('.dagger-dialogue-tavern')!;
  const merchantRoot = shell.querySelector<HTMLElement>('.dagger-dialogue-merchant')!;
  const retainerRoot = shell.querySelector<HTMLElement>('.dagger-dialogue-retainer')!;
  const spellSales = shell.querySelector<HTMLElement>('.dagger-dialogue-spells')!;
  const summoningRoot = shell.querySelector<HTMLElement>('.dagger-dialogue-summoning')!;
  const summoningOffer = shell.querySelector<HTMLDialogElement>('.dagger-daedric-offer')!;
  const itemMaker = shell.querySelector<HTMLElement>('.dagger-dialogue-itemmaker')!;
  const potionMaker = shell.querySelector<HTMLElement>('.dagger-dialogue-potionmaker')!;
  const spellMaker = shell.querySelector<HTMLElement>('.dagger-dialogue-spellmaker')!;
  const tabs = shell.querySelector<HTMLElement>('.dagger-dialogue-tabs')!;
  const serviceList = shell.querySelector<HTMLElement>('.dagger-dialogue-service-list')!;
  const pages = Array.from(shell.querySelectorAll<HTMLElement>('.dagger-dialogue-page'));
  const backButton = shell.querySelector<HTMLButtonElement>('.dagger-dialogue-back')!;
  const closeButton = shell.querySelector<HTMLButtonElement>('.dagger-dialogue-close')!;

  let suppressed = false;
  let current: DialogueProjection | null = null;
  let conversation: string | null = null;
  let page: string | null = null;
  let services: DialogueProjection['services'] = [];

  const pageFocus = (): HTMLElement | null => {
    const shown = pages.find(element => element.dataset.page === page);
    if (!shown) return null;
    const usable = (element: HTMLElement): boolean => !element.closest('[hidden]') && !element.closest('details:not([open]) > :not(summary)');
    return Array.from(shown.querySelectorAll<HTMLElement>(FOCUSABLE)).find(usable) ?? null;
  };
  const showPage = (next: string, focus: boolean): void => {
    page = next;
    window_.dataset.page = next;
    if (next === CHOOSER) window_.dataset.skin = 'parchment';
    else delete window_.dataset.skin;
    for (const element of pages) element.hidden = element.dataset.page !== next;
    tabs.hidden = services.length <= 1 || next === CHOOSER;
    backButton.hidden = !current?.activeService && (next === CHOOSER || services.length <= 1);
    for (const tab of tabs.querySelectorAll<HTMLElement>('[role="tab"]')) tab.setAttribute('aria-selected', String(tab.dataset.service === next));
    if (!focus) return;
    (pageFocus() ?? backButton).focus();
  };
  const choose = (event: Event): void => {
    const control = (event.target as HTMLElement).closest<HTMLElement>('[data-service]');
    if (!suppressed && control?.dataset.service && services.some(service => service.id === control.dataset.service))
      showPage(control.dataset.service, true);
  };
  serviceList.addEventListener('click', choose);
  tabs.addEventListener('click', choose);

  const returnToTalk = (): void => {
    if (!suppressed && current) send({ action: 'dialogue-talk', revision: current.revision });
  };
  const close = (): void => {
    if (!suppressed && current) send({ action: 'dialogue-close', revision: current.revision });
  };
  const back = (): void => {
    if (current?.activeService) returnToTalk();
    else if (page !== null && page !== CHOOSER && services.length > 1) showPage(CHOOSER, true);
    else close();
  };
  backButton.addEventListener('click', back);
  closeButton.addEventListener('click', close);
  window_.addEventListener('cancel', event => { event.preventDefault(); back(); });
  summoningOffer.addEventListener('cancel', event => event.preventDefault());

  tavernRoot.addEventListener('click', event => {
    const control = (event.target as HTMLElement).closest<HTMLButtonElement>('button[data-tavern-item]');
    const option = current?.tavern?.menu.find(item => item.id === control?.dataset.tavernItem);
    if (!suppressed && option && current?.tavern?.hungry) send({ action: 'tavern-buy', revision: current.revision, key: option.id, amount: option.price });
  });
  trainingSkills.addEventListener('click', event => {
    const control = (event.target as HTMLElement).closest<HTMLButtonElement>('button[data-training-skill]');
    const offer = current?.training;
    const skill = offer?.skills.find(value => value.id === control?.dataset.trainingSkill);
    if (suppressed || !skill || !offer || !current || !skill.trainable) return;
    const asked = { revision: current.revision, key: skill.id, price: offer.price };
    const hours = offer.durationHours;
    ask({
      message: `Train ${skill.label} for ${offer.price} gold? It takes ${hours} hour${hours === 1 ? '' : 's'}.`,
      accept: 'Train',
      onAccept: () => {
        if (!suppressed && current?.revision === asked.revision && current.training?.price === asked.price)
          send({ action: 'training-commit', revision: asked.revision, key: asked.key, amount: asked.price, confirm: true });
      },
    });
  });
  spellSales.addEventListener('click', event => {
    const control = (event.target as HTMLElement).closest<HTMLButtonElement>('button');
    if (control && !control.disabled) spellAction(control, send, ask, () => {});
  });

  const shop = mountShop(merchantRoot, send, ask);
  const retainer = mountRetainer(retainerRoot, send);

  return {
    window: window_,
    summoningOffer,
    close,
    back,
    panel(direction) {
      if (suppressed || services.length < 2) return;
      const index = services.findIndex(service => service.id === page);
      const next = index < 0 ? (direction > 0 ? 0 : services.length - 1) : (index + direction + services.length) % services.length;
      showPage(services[next]!.id, true);
    },
    initialFocus: pageFocus,
    update(value, isSuppressed, spellbook) {
      suppressed = isSuppressed;
      renderSpellSales(spellSales, spellbook);
      const summoning = spellbook?.summoning ?? null;
      const offer = Boolean(summoning?.offerRevision);
      redraw(offer ? summoningOffer : summoningRoot, JSON.stringify(summoning), () => renderSummoning(offer ? summoningOffer : summoningRoot, summoning, send, ask));
      if (offer) { redraw(summoningRoot, '', () => summoningRoot.replaceChildren()); if (!summoningOffer.open) summoningOffer.showModal(); }
      else if (summoningOffer.open) summoningOffer.close();
      renderItemMaker(itemMaker, spellbook?.itemMaker ?? null, send, ask);
      renderPotionMaker(potionMaker, spellbook?.potionMaker ?? null, send);
      renderSpellMaker(spellMaker, spellbook?.maker ?? null, send, ask);

      const dialogue = suppressed ? null : value.activation?.dialogue ?? null;
      const nonTalkServices = dialogue ? dialogue.services.filter(service => service.id !== 'talk') : [];
      const activeService = dialogue?.activeService && nonTalkServices.some(s => s.id === dialogue.activeService)
        ? dialogue.activeService
        : null;
      const shouldOpen = dialogue !== null && nonTalkServices.length > 0
        && (activeService !== null || value.worldsTalk === undefined);

      current = shouldOpen ? dialogue : null;
      const tavern = current?.tavern ?? null;
      redraw(tavernRoot, JSON.stringify(tavern), () => {
        tavernRoot.replaceChildren();
        if (!tavern) return;
        const title = document.createElement('h3'); title.textContent = 'Food and drink'; tavernRoot.append(title);
        if (!tavern.hungry) { const note = document.createElement('p'); note.textContent = 'You are not hungry.'; tavernRoot.append(note); }
        for (const item of tavern.menu) {
          const control = button(`${item.label} — ${item.price} gold`); control.dataset.tavernItem = item.id;
          control.disabled = !tavern.hungry; tavernRoot.append(control);
        }
      });
      shop.update(current?.merchant ?? null);
      retainer.update(current?.retainer ?? null, value.inventory?.encumbrance ?? null);

      if (!shouldOpen || current === null) {
        conversation = null;
        page = null;
        services = [];
        if (window_.open) window_.close();
        return;
      }

      const fresh = !window_.open || conversation !== current.targetLabel;
      conversation = current.targetLabel;
      services = nonTalkServices;
      redraw(serviceList, JSON.stringify(services), () => {
        serviceList.replaceChildren(...services.map(service => { const control = button(service.label); control.dataset.service = service.id; return control; }));
        tabs.replaceChildren(...services.map(service => {
          const control = button(service.label);
          control.setAttribute('role', 'tab');
          control.dataset.service = service.id;
          return control;
        }));
      });
      target.textContent = current.targetLabel + (current.questContacts?.length ? ' — quest contact' : '');
      const offerTraining = current.training ?? null;
      if (offerTraining) {
        const hours = offerTraining.durationHours;
        trainingSummary.textContent = `${offerTraining.price} gold for ${hours} hour${hours === 1 ? '' : 's'}${offerTraining.member ? ' (member rate)' : ''}.`;
      }
      redraw(trainingSkills, JSON.stringify(offerTraining?.skills ?? null), () => trainingSkills.replaceChildren(...(offerTraining?.skills ?? []).map(skill => {
        const row = document.createElement('div');
        row.className = 'dagger-training-row';
        const label = document.createElement('span');
        label.textContent = skill.label;
        const level = document.createElement('span');
        level.className = 'dagger-training-level';
        level.textContent = `${skill.permanentValue} / ${skill.maximumValue}`;
        const control = button(skill.trainable ? 'Train' : 'Mastered here');
        control.dataset.trainingSkill = skill.id;
        control.disabled = !skill.trainable;
        control.setAttribute('aria-label', `Train ${skill.label}`);
        row.append(label, level, control);
        return row;
      })));

      const opening = !window_.open;
      const start = activeService ?? (services.length === 1 ? services[0]!.id : CHOOSER);
      const keep = !fresh && page !== null && activeService === null
        && (page === CHOOSER ? services.length > 1 : services.some(service => service.id === page));
      showPage(keep ? page! : start, false);
      if (opening) window_.showModal();
      if (fresh) showPage(start, true);
    },
  };
}

function mountShop(root: HTMLElement, send: Send, ask: (question: ConfirmQuestion) => void): { update(value: MerchantProjection | null): void } {
  const purse = document.createElement('p');
  purse.className = 'dagger-shop-purse';
  const result = document.createElement('p');
  result.className = 'dagger-shop-result';
  result.setAttribute('role', 'status');
  const repairs = document.createElement('section');
  repairs.className = 'dagger-shop-repairs';
  let current: MerchantProjection | null = null;
  const claim = (action: string, item: MerchantItemProjection, amount: number, confirm = false): void => {
    if (current === null) return;
    send(action === 'merchant-repair' || action === 'merchant-identify'
      ? { action, revision: current.revision, item: item.key }
      : { action, revision: current.revision, item: item.key, amount, ...(confirm ? { confirm: true } : {}) });
  };
  const sideOf = (side: TransferSideName): 'buy' | 'sell' => side === 'source' ? 'buy' : 'sell';
  const breakdownText = (lines: readonly string[] | null | undefined): string | null =>
    lines && lines.length > 0 ? lines.join('\n') : null;
  const priceOf = (side: TransferSideName, item: MerchantItemProjection, amount: number): number | null => {
    if (amount === 1) return Number(item.unitPrice);
    const quote = current?.quote;
    return quote && quote.item === item.key && quote.side === sideOf(side) && quote.amount === amount ? quote.total : null;
  };
  const priceTooltipOf = (side: TransferSideName, item: MerchantItemProjection, amount: number): string | null => {
    if (amount === 1) return breakdownText(item.priceBreakdown);
    const quote = current?.quote;
    return quote && quote.item === item.key && quote.side === sideOf(side) && quote.amount === amount
      ? breakdownText(quote.priceBreakdown) : null;
  };
  const quoteFor = (side: TransferSideName, key: string, amount: number): void => {
    if (current !== null && amount > 1) send({ action: 'merchant-quote', revision: current.revision, item: key, key: sideOf(side), amount });
  };
  let waiting: { side: TransferSideName; key: string; command: string; amount: number } | null = null;
  const trade = (side: TransferSideName, key: string, command: string, amount: number): void => {
    const merchant = current;
    const item = merchant === null ? undefined : (side === 'source' ? merchant.stock : merchant.playerItems).find(row => row.key === key);
    if (merchant === null || item === undefined) return;
    const what = amount > 1 ? `${amount} × ${item.label}` : item.label;
    if (command === 'merchant-shoplift') {
      ask({ message: `Steal ${what}? If you are caught, it is a crime.`, accept: 'Steal', onAccept: () => claim(command, item, amount) });
      return;
    }
    if (command !== 'merchant-buy' && command !== 'merchant-sell') { claim(command, item, amount); return; }
    const total = priceOf(side, item, amount);
    if (total === null) { waiting = { side, key, command, amount }; quoteFor(side, key, amount); return; }
    if (amount === 1 ? total >= merchant.largeTradeGold : merchant.quote?.confirm === true) {
      ask({ message: `${command === 'merchant-buy' ? 'Buy' : 'Sell'} ${what} for ${formatNumber(total)} gold?`,
        accept: command === 'merchant-buy' ? 'Buy' : 'Sell', onAccept: () => claim(command, item, amount, true) });
    } else claim(command, item, amount);
  };
  const transfer = mountTransfer(root, {
    command(side, key, command, amount) { waiting = null; trade(side, key, command, amount); },
    amount(side, key, amount) { quoteFor(side, key, amount); },
  });
  root.prepend(purse);
  root.append(result, repairs);
  repairs.addEventListener('click', event => {
    const control = (event.target as HTMLElement).closest<HTMLButtonElement>('button[data-repair]');
    if (control && current) send({ action: 'merchant-collect-repair', revision: current.revision, key: control.dataset.repair! });
  });

  const row = (item: MerchantItemProjection, commands: TransferRow['commands'], seller: boolean): TransferRow => {
    const unit = Number(item.unitPrice);
    const facts = [`${formatNumber(unit)} gold each`,
      seller && item.maximumCondition > 0 && item.currentCondition < item.maximumCondition
        ? `condition ${item.currentCondition}/${item.maximumCondition}` : null,
      item.identified ? null : 'unidentified', item.stolen ? 'stolen' : null].filter((part): part is string => part !== null).join(' · ');
    return { key: item.key, label: item.label, icon: item.icon ?? null, iconTint: item.iconTint ?? null, enchanted: item.enchanted === true,
      stealable: commands.some(command => command.id === 'merchant-shoplift'),
      quantity: item.maximumQuantity > 1 ? String(item.quantity) : null,
      maximumQuantity: item.maximumQuantity, facts, commands, refusal: item.refusal ?? null,
      price: commands.some(command => command.takesAmount && command.id !== 'merchant-shoplift') ? amount => priceOf(seller ? 'pack' : 'source', item, amount) : undefined,
      priceTooltip: commands.some(command => command.takesAmount && command.id !== 'merchant-shoplift') ? amount => priceTooltipOf(seller ? 'pack' : 'source', item, amount) : undefined };
  };

  return {
    update(value) {
      current = value;
      root.hidden = value === null;
      if (value === null) { transfer.update(null); return; }
      purse.textContent = `You carry ${value.gold} gold.`;
      result.textContent = value.result;
      transfer.update({
        source: { title: 'For sale', empty: 'Nothing for sale.', rows: value.buyAvailable ? value.stock.map(item => row(item, [
          ...(item.canBuy ? [{ id: 'merchant-buy', label: 'Buy', takesAmount: true }] : []),
          ...(item.canBuy && value.shopliftAvailable !== false ? [{ id: 'merchant-shoplift', label: 'Steal', danger: true, takesAmount: true }] : []),
        ], false)) : [] },
        pack: { title: 'Your items', empty: 'You carry nothing this shop deals in.',
          rows: value.sellAvailable || value.repairAvailable || value.identifyAvailable ? value.playerItems.map(item => row(item, [
            ...(value.sellAvailable && item.canSell ? [{ id: 'merchant-sell', label: 'Sell', takesAmount: true }] : []),
            ...(item.canRepair === true ? [{ id: 'merchant-repair', label: item.repairCost == null ? 'Repair' : `Repair · ${item.repairCost} gold`, tooltip: breakdownText(item.repairPriceBreakdown) }] : []),
            ...(item.canIdentify === true ? [{ id: 'merchant-identify', label: item.identifyCost == null ? 'Identify' : `Identify · ${item.identifyCost} gold`, tooltip: breakdownText(item.identifyPriceBreakdown) }] : []),
          ], true)) : [] },
      });
      transfer.refreshTotals();
      const pending = waiting;
      if (pending !== null && value.quote && value.quote.item === pending.key && value.quote.amount === pending.amount) {
        waiting = null;
        trade(pending.side, pending.key, pending.command, pending.amount);
      }
      redraw(repairs, JSON.stringify(value.repairAvailable ? value.repairs : []), () => {
        repairs.replaceChildren();
        if (!value.repairAvailable || value.repairs.length === 0) return;
        const title = document.createElement('h4'); title.textContent = 'Repairs';
        const list = document.createElement('ul');
        for (const repair of value.repairs) {
          const entry = document.createElement('li');
          entry.textContent = `${repair.label ?? repair.definition} · ${repair.status ?? (repair.ready ? 'ready' : 'in progress')}`;
          if (repair.ready) {
            const collect = button('Collect');
            collect.dataset.repair = repair.requestId;
            entry.append(' ', collect);
          }
          list.append(entry);
        }
        repairs.append(title, list);
      });
    },
  };
}

function mountRetainer(root: HTMLElement, send: Send): { update(value: RetainerProjection | null, encumbrance: Encumbrance | null): void } {
  const result = document.createElement('p');
  result.className = 'dagger-retainer-result';
  result.setAttribute('role', 'status');
  let current: RetainerProjection | null = null;

  const transfer = mountTransfer(root, {
    command(_side, key, command, amount) {
      if (current === null) return;
      if (command === 'retainer-equip' || command === 'retainer-unequip') {
        send({ action: command, revision: current.revision, item: key });
        return;
      }
      if (command === 'retainer-give' || command === 'retainer-take') {
        const list = command === 'retainer-give' ? current.playerItems : current.retainerItems;
        const item = list.find(row => row.key === key);
        const isStack = item ? item.maximumQuantity > 1 : key.startsWith('stack:');
        send(isStack
          ? { action: command, revision: current.revision, item: key, amount }
          : { action: command, revision: current.revision, item: key });
      }
    },
  });
  root.append(result);

  const factsFor = (item: RetainerItemProjection): string => {
    const equipped = item.equippedSlotLabels && item.equippedSlotLabels.length > 0
      ? `Equipped: ${item.equippedSlotLabels.join(', ')}`
      : item.equippedSlots.length > 0
        ? `Equipped: ${item.equippedSlots.join(', ')}`
        : null;
    const weight = item.weightKilograms > 0 ? `${item.weightKilograms.toFixed(item.weightKilograms % 1 === 0 ? 0 : 2)} kg` : null;
    const value = item.value > 0 ? `${formatNumber(item.value)} gold` : null;
    const condition = item.maximumCondition > 0 && item.currentCondition < item.maximumCondition
      ? `condition ${item.currentCondition}/${item.maximumCondition}` : null;
    return [equipped, weight, value, condition, item.identified ? null : 'unidentified']
      .filter((part): part is string => part !== null)
      .join(' · ');
  };

  const toRow = (item: RetainerItemProjection, commands: TransferRow['commands']): TransferRow => ({
    key: item.key,
    label: item.label,
    icon: item.icon ?? null,
    iconTint: item.iconTint ?? null,
    enchanted: item.enchanted === true,
    quantity: item.maximumQuantity > 1 ? String(item.quantity) : null,
    maximumQuantity: item.maximumQuantity,
    facts: factsFor(item),
    refusal: item.transferRefusal ?? item.equipRefusal ?? null,
    commands,
  });

  return {
    update(value, encumbrance) {
      current = value;
      root.hidden = value === null;
      if (value === null) {
        result.textContent = '';
        transfer.update(null);
        return;
      }
      result.textContent = value.result;
      transfer.update({
        source: {
          title: `${value.name} (${value.role})`,
          empty: `${value.name} carries nothing.`,
          rows: value.retainerItems.map(item => toRow(item, [
            ...(item.canEquip ? [{ id: 'retainer-equip', label: 'Equip' }] : []),
            ...(item.canUnequip ? [{ id: 'retainer-unequip', label: 'Unequip' }] : []),
            { id: 'retainer-take', label: 'Take', disabled: item.transferRefusal != null, takesAmount: true },
          ])),
        },
        pack: {
          title: 'Your pack',
          empty: 'You carry nothing to give.',
          rows: value.playerItems.map(item => toRow(item, [
            { id: 'retainer-give', label: 'Give', disabled: item.transferRefusal != null, takesAmount: true },
          ])),
        },
        encumbrance,
      });
    },
  };
}
