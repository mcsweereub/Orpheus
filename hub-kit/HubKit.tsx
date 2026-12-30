// hub-kit 4: the few parts of the kit that need behaviour or ARIA, for React modules. Copy it next to hub-kit.css.
// Everything else is just a class name: <button className="hk-btn hk-primary">, <div className="hk-card">.
// No dependencies besides React 18 or 19.

import {
  useEffect, useId, useRef, useState,
  type ButtonHTMLAttributes, type CSSProperties, type KeyboardEvent, type MouseEvent, type ReactNode,
} from "react";

/**
 * Re-renders when the user changes Orpheus's theme. Only needed by code that draws with theme colours itself
 * (canvas, chart libraries); CSS follows the theme on its own.
 *   const { color } = useHubTheme();  ctx.strokeStyle = color("--hub-accent");
 */
export function useHubTheme() {
  const [, redraw] = useState(0);
  useEffect(() => {
    const changed = () => redraw((n) => n + 1);
    window.addEventListener("hubtheme", changed);
    return () => window.removeEventListener("hubtheme", changed);
  }, []);
  const root = document.documentElement;
  return {
    light: root.getAttribute("data-hub-theme") === "light",
    color: (name: `--hub-${string}`) => getComputedStyle(root).getPropertyValue(name).trim(),
  };
}

/** Which item an arrow, Home or End key moves to, or -1 for any other key. */
function step(key: string, at: number, count: number) {
  if (key === "ArrowRight" || key === "ArrowDown") return (at + 1) % count;
  if (key === "ArrowLeft" || key === "ArrowUp") return at <= 0 ? count - 1 : at - 1;
  if (key === "Home") return 0;
  if (key === "End") return count - 1;
  return -1;
}

export interface Tab<K extends string> {
  key: K;
  label: string;
  count?: number;
}

/**
 * The module's one inner nav. The arrow keys move between tabs; Tab goes on into the page.
 *   <Tabs label="Finigan" tabs={TABS} current={view} onChange={setView}>{the current view}</Tabs>
 * With `side` it runs down the left; the wrapper is then the hk-split layout.
 */
export function Tabs<K extends string>(props: {
  label: string;
  tabs: readonly Tab<K>[];
  current: K;
  onChange: (key: K) => void;
  side?: boolean;
  children: ReactNode;
}) {
  const { label, tabs, current, onChange, side, children } = props;
  const id = useId();
  const list = useRef<HTMLDivElement>(null);

  function onKeyDown(e: KeyboardEvent) {
    const next = step(e.key, tabs.findIndex((t) => t.key === current), tabs.length);
    if (next < 0) return;
    e.preventDefault();
    onChange(tabs[next].key);
    list.current?.querySelectorAll<HTMLElement>("[role=tab]")[next]?.focus();
  }

  return (
    <div className={side ? "hk-split" : "hk-stack"}>
      <div ref={list} className={side ? "hk-tabs hk-tabs-side" : "hk-tabs"} role="tablist" aria-label={label}
           aria-orientation={side ? "vertical" : "horizontal"} onKeyDown={onKeyDown}>
        {tabs.map((t) => (
          <button key={t.key} type="button" className="hk-tab" role="tab" id={`${id}-${t.key}`} aria-controls={`${id}-panel`}
                  aria-selected={t.key === current} tabIndex={t.key === current ? 0 : -1} onClick={() => onChange(t.key)}>
            {t.label}
            {t.count !== undefined && <span className="hk-count">{t.count}</span>}
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`${id}-panel`} aria-labelledby={`${id}-${current}`}>{children}</div>
    </div>
  );
}

export interface MenuItem {
  label: string;
  onClick: () => void;
  shortcut?: string;
  danger?: boolean;
  disabled?: boolean;
}

/**
 * A button that opens a menu. Arrow keys move, Enter picks, Esc closes and returns to the button, and clicking
 * anywhere else closes it.
 *   <Menu label="More" items={[{ label: "Rename", onClick: rename }, { label: "Delete note", danger: true, onClick: del }]} />
 */
export function Menu({ label, items, right }: { label: string; items: readonly MenuItem[]; right?: boolean }) {
  const [open, setOpen] = useState(false);
  const anchor = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const choices = () => Array.from(anchor.current?.querySelectorAll<HTMLElement>("[role=menuitem]:not(:disabled)") ?? []);

  useEffect(() => {
    if (!open) return;
    choices()[0]?.focus();
    const outside = (e: PointerEvent) => {
      if (!anchor.current?.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener("pointerdown", outside);
    return () => document.removeEventListener("pointerdown", outside);
  }, [open]);

  function close() {
    setOpen(false);
    button.current?.focus();
  }

  function onKeyDown(e: KeyboardEvent) {
    if (!open) return;
    if (e.key === "Escape") {
      e.stopPropagation(); // so a dialog around the menu stays open
      close();
      return;
    }
    if (e.key === "Tab") {
      setOpen(false);
      return;
    }
    const all = choices();
    const next = step(e.key, all.indexOf(document.activeElement as HTMLElement), all.length);
    if (next < 0) return;
    e.preventDefault();
    all[next]?.focus();
  }

  return (
    <div ref={anchor} className="hk-menu-anchor" onKeyDown={onKeyDown}>
      <button ref={button} type="button" className="hk-btn" aria-haspopup="menu" aria-expanded={open} onClick={() => setOpen(!open)}>
        {label} <span aria-hidden="true">▾</span>
      </button>
      <div className={right ? "hk-menu hk-menu-right" : "hk-menu"} role="menu" aria-label={label} data-open={open ? "" : undefined}>
        {items.map((item) => (
          <button key={item.label} type="button" role="menuitem" tabIndex={-1} disabled={item.disabled}
                  className={item.danger ? "hk-menu-item hk-danger" : "hk-menu-item"}
                  onClick={() => { close(); item.onClick(); }}>
            {item.label}
            {item.shortcut && <kbd>{item.shortcut}</kbd>}
          </button>
        ))}
      </div>
    </div>
  );
}

/**
 * A button that can be busy. It keeps its width and label, shows the ring and ignores more clicks. If onClick returns
 * a promise it is busy until that settles; or set `busy` yourself. Pass hk-primary and friends in className.
 *   <Button className="hk-primary" onClick={() => save()}>Save</Button>
 * A failed promise is not caught here: catch it in onClick and show the error.
 */
export function Button({ busy, onClick, className, type = "button", ...rest }:
  Omit<ButtonHTMLAttributes<HTMLButtonElement>, "onClick"> & {
    busy?: boolean;
    onClick?: (e: MouseEvent<HTMLButtonElement>) => unknown;
  }) {
  const [waiting, setWaiting] = useState(false);
  const running = useRef(false); // set at once, so a double click can't slip in before the next render
  const working = busy || waiting;

  function click(e: MouseEvent<HTMLButtonElement>) {
    if (working || running.current) {
      e.preventDefault(); // so a submit button doesn't send the form again
      return;
    }
    const result = onClick?.(e);
    if (result instanceof Promise) {
      running.current = true;
      setWaiting(true);
      void result.finally(() => {
        running.current = false;
        setWaiting(false);
      });
    }
  }

  return (
    <button {...rest} type={type} className={className ? `hk-btn ${className}` : "hk-btn"} onClick={click}
            aria-busy={working || undefined} aria-disabled={working || rest["aria-disabled"]} />
  );
}

/** A small ring for one part of a page that takes 1 to 10s. `label` is read out, not shown. */
export function Spinner({ label = "Loading", delay }: { label?: string; delay?: boolean }) {
  return (
    <span className={delay ? "hk-spinner hk-delay" : "hk-spinner"} role="status">
      <span className="hk-sr">{label}</span>
    </span>
  );
}

/**
 * Grey shapes for a page that takes 1 to 10s to load. Make them roughly the shape of what is coming.
 *   <Skeleton label="Loading accounts" shape="row" count={5} delay />
 */
export function Skeleton({ label = "Loading", shape = "line", count = 1, fade, delay }: {
  label?: string;
  shape?: "line" | "block" | "row";
  count?: number;
  fade?: boolean;
  delay?: boolean;
}) {
  const one = ["hk-skeleton", shape !== "line" && `hk-skeleton-${shape}`, fade && "hk-fade"].filter(Boolean).join(" ");
  return (
    <div className={delay ? "hk-stack hk-delay" : "hk-stack"} role="status">
      <span className="hk-sr">{label}</span>
      {Array.from({ length: count }, (_, i) => <span key={i} className={one} aria-hidden="true" />)}
    </div>
  );
}

/**
 * For work over 10s. Give `value` (0 to `max`) when the amount is known, and leave it out when it isn't.
 * Put words beside it saying what's happening, and a Cancel button where the work can be stopped.
 *   <Progress label="Importing statement" value={done} max={total} />
 */
export function Progress({ label, value, max = 100 }: { label: string; value?: number; max?: number }) {
  const now = value === undefined || !(max > 0) ? undefined : Math.min(max, Math.max(0, value || 0));
  return (
    <div className="hk-progress" role="progressbar" aria-label={label} aria-valuemin={0} aria-valuemax={max > 0 ? max : 100}
         aria-valuenow={now} style={now === undefined ? undefined : ({ "--hk-value": now / max } as CSSProperties)}>
      <i />
    </div>
  );
}
