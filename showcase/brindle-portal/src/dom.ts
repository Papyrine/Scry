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

export function messageOf(error: unknown): string {
  if (error instanceof Error) {
    return error.message;
  }

  return String(error);
}
