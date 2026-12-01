// Observe committed message bubbles inside both the scrollable transcript and the page viewport.
export function observeVisibleMessages(transcript: HTMLElement, acknowledge: (ids: string[]) => Promise<boolean>) {
  const bubbles = [...transcript.querySelectorAll<HTMLElement>('[data-unread-incoming="true"]')];
  let disposed = false, busy = false, frame = 0, retry = 0;
  const sent = new Set<string>();
  function schedule() {
    if (!disposed && !frame) frame = requestAnimationFrame(() => { frame = 0; void inspect(); });
  }
  async function inspect() {
    if (disposed || busy || !transcript.isConnected || document.visibilityState !== "visible" || !document.hasFocus()) return;
    const rect = transcript.getBoundingClientRect();
    const top = Math.max(0, rect.top), bottom = Math.min(innerHeight, rect.bottom);
    const left = Math.max(0, rect.left), right = Math.min(innerWidth, rect.right);
    const ids = bubbles.filter(node => {
      const box = node.getBoundingClientRect();
      const y1 = Math.max(top, box.top), y2 = Math.min(bottom, box.bottom);
      const x1 = Math.max(left, box.left), x2 = Math.min(right, box.right);
      if (!node.isConnected || sent.has(node.dataset.messageId!) || box.height <= 0 ||
          y2 - y1 < Math.min(12, box.height) || x2 <= x1) return false;
      return node.contains(document.elementFromPoint((x1 + x2) / 2, (y1 + y2) / 2));
    }).slice(0, 100).map(node => node.dataset.messageId!);
    if (!ids.length) return;
    busy = true;
    try {
      if (await acknowledge(ids)) ids.forEach(id => sent.add(id));
    } catch { /* Retry only while the same bubbles remain in view. */ }
    finally {
      busy = false;
      if (!disposed) { window.clearTimeout(retry); retry = window.setTimeout(schedule, 1500); }
    }
  }
  const observer = new IntersectionObserver(schedule, { threshold: [0, 0.1, 1] });
  bubbles.forEach(node => observer.observe(node));
  window.addEventListener("scroll", schedule, true);
  window.addEventListener("resize", schedule);
  window.addEventListener("pointerup", schedule, true);
  window.addEventListener("keyup", schedule, true);
  window.addEventListener("focus", schedule);
  document.addEventListener("visibilitychange", schedule);
  schedule();
  return () => {
    disposed = true; observer.disconnect(); cancelAnimationFrame(frame); window.clearTimeout(retry);
    window.removeEventListener("scroll", schedule, true);
    window.removeEventListener("resize", schedule);
    window.removeEventListener("pointerup", schedule, true);
    window.removeEventListener("keyup", schedule, true);
    window.removeEventListener("focus", schedule);
    document.removeEventListener("visibilitychange", schedule);
  };
}
