// The page is built with the DOM and nothing else. No markup is ever made from text, so nothing a
// claim says can become an element, and no element is given a style attribute, which the gateway's
// content policy would refuse.

type Child = Node | string | null | undefined | false;

interface Properties {
  readonly class?: string;
  readonly id?: string;
  /** What a test finds the element by. */
  readonly test?: string;
  readonly title?: string | null | undefined;
  readonly href?: string;
  readonly type?: string;
  readonly value?: string;
  readonly name?: string;
  readonly for?: string;
  readonly src?: string;
  readonly alt?: string;
  readonly placeholder?: string;
  readonly disabled?: boolean;
  readonly required?: boolean;
  readonly selected?: boolean;
  readonly role?: string;
  readonly label?: string;
  readonly current?: string;
  readonly "aria-describedby"?: string;
  readonly "aria-labelledby"?: string;
  readonly data?: Readonly<Record<string, string>>;
  readonly click?: (event: MouseEvent) => void;
}

export function h<K extends keyof HTMLElementTagNameMap>(tag: K, properties: Properties = {}, ...children: Child[]): HTMLElementTagNameMap[K] {
  const element = document.createElement(tag);
  const { class: className, test, data, click, disabled, required, selected, label, current, title, ...attributes } = properties;
  if (className !== undefined) {
    element.className = className;
  }

  if (test !== undefined) {
    element.dataset["testid"] = test;
  }

  for (const [key, value] of Object.entries(data ?? {})) {
    element.dataset[key] = value;
  }

  for (const [key, value] of Object.entries(attributes)) {
    element.setAttribute(key, value);
  }

  if (title !== undefined &&
      title !== null) {
    element.title = title;
  }

  if (label !== undefined) {
    element.setAttribute("aria-label", label);
  }

  if (current !== undefined) {
    element.setAttribute("aria-current", current);
  }

  if (disabled === true) {
    element.setAttribute("disabled", "");
  }

  if (required === true) {
    element.setAttribute("required", "");
  }

  if (selected === true) {
    element.setAttribute("selected", "");
  }

  if (click !== undefined) {
    (element as HTMLElement).addEventListener("click", click);
  }

  append(element, children);
  return element;
}

export function append(parent: Element, children: readonly Child[]): void {
  for (const child of children) {
    if (child !== null &&
        child !== undefined &&
        child !== false) {
      parent.append(child);
    }
  }
}

/** A term and what it is, for a list of facts. */
export function fact(term: string, value: Child, test?: string): readonly [HTMLElement, HTMLElement] {
  let properties: Properties = {};
  if (test !== undefined) {
    properties = { test };
  }

  return [h("dt", {}, term), h("dd", properties, value)];
}

/** What the browser's tab, and a screen reader opening the page, calls it. */
export function title(page: string): void {
  document.title = `${page} · Brindle Mutual`;
}

// Nothing has the focus once what had it is taken off the page, or turned off: a link that was
// followed, a button while its answer is waited for. The browser then starts again from the top.
function lost(): boolean {
  return document.activeElement === null || document.activeElement === document.body;
}

/** Gives this the focus, where nothing has it. */
export function recover(element: HTMLElement | null): void {
  if (element !== null &&
      lost()) {
    element.focus();
  }
}

/** Starts somebody who has just arrived at a page at its heading, where nothing else has the focus. */
export function arrive(root: ParentNode): void {
  const heading = root.querySelector("h1");
  heading?.setAttribute("tabindex", "-1");
  recover(heading);
}

/**
 * Draws something again in place of what is there. What had the focus is found again by its id, and
 * where somebody was typing they still are.
 */
export function redraw(root: Element, ...children: readonly Node[]): void {
  const held = root.contains(document.activeElement) ? document.activeElement : null;
  const place = held instanceof HTMLInputElement ? [held.selectionStart, held.selectionEnd] as const : null;
  root.replaceChildren(...children);
  if (held === null ||
      held.id === "") {
    return;
  }

  const again = document.getElementById(held.id);
  again?.focus({ preventScroll: true });
  if (again instanceof HTMLInputElement &&
      place !== null) {
    again.setSelectionRange(...place);
  }
}

/** Ties a box to what is said to be wrong with it, so that whoever is in the box is told. */
export function markWrong(box: Element, error: Element): void {
  box.setAttribute("aria-invalid", "true");
  box.setAttribute("aria-describedby", error.id);
}

export function unmark(box: Element): void {
  box.removeAttribute("aria-invalid");
  box.removeAttribute("aria-describedby");
}

export function messageOf(error: unknown): string {
  if (error instanceof Error) {
    return error.message;
  }

  return String(error);
}
