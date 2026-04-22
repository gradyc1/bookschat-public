/** Base URL for the ASP.NET API (default matches Properties/launchSettings.json http profile). */
const API_BASE = "http://localhost:5115";

const threadEl = document.getElementById("thread");
const formEl = document.getElementById("composer");
const inputEl = document.getElementById("input");
const sendBtn = document.getElementById("send");

/** @type {{ role: 'user' | 'assistant', content: string }[]} */
const history = [];

function appendBubble(role, text, { error = false } = {}) {
  const div = document.createElement("div");
  div.className = `msg ${error ? "error" : role}`;
  div.textContent = text;
  threadEl.appendChild(div);
  threadEl.scrollTop = threadEl.scrollHeight;
}

formEl.addEventListener("submit", async (e) => {
  e.preventDefault();
  const text = inputEl.value.trim();
  if (!text) return;

  appendBubble("user", text);
  inputEl.value = "";
  sendBtn.disabled = true;

  const priorHistory = [...history];

  try {
    const res = await fetch(`${API_BASE}/api/chat`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ message: text, history: priorHistory }),
    });

    const payload = await res.json().catch(() => ({}));
    if (!res.ok) {
      const err = payload.error ?? res.statusText;
      appendBubble("assistant", `Request failed: ${err}`, { error: true });
      return;
    }

    const reply = payload.reply ?? "";
    appendBubble("assistant", reply);
    history.push({ role: "user", content: text });
    history.push({ role: "assistant", content: reply });
  } catch (err) {
    appendBubble("assistant", `Network error: ${err?.message ?? err}`, { error: true });
  } finally {
    sendBtn.disabled = false;
    inputEl.focus();
  }
});

appendBubble(
  "assistant",
  'Hi! Ask for recommendations, or say things like "add book 5 to my list" or "show my list." Use the sidebar for quick examples.'
);

/* Sidebar: clicking an example prompt populates the input (doesn't auto-send). */
document.querySelectorAll(".prompts li[data-prompt]").forEach((li) => {
  li.addEventListener("click", () => {
    inputEl.value = li.dataset.prompt;
    inputEl.focus();
  });
});
