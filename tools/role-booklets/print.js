"use strict";

const roles = new Map([
  ["aldeao", "Aldeão"],
  ["cacador", "Caçador"],
  ["cao-lobo", "Cão-Lobo"],
  ["crianca-selvagem", "Criança Selvagem"],
  ["cupido", "Cupido"],
  ["domador-de-ursos", "Domador de Ursos"],
  ["feiticeira", "Feiticeira"],
  ["flautista", "Flautista"],
  ["idiota-da-aldeia", "Idiota da Aldeia"],
  ["juiz-gago", "Juiz Gago"],
  ["lobisomem", "Lobisomem"],
  ["manipulador", "Manipulador"],
  ["protetor", "Protetor"],
  ["raposa", "Raposa"],
  ["vidente", "Vidente"]
]);

const defaults = ["aldeao", "lobisomem", "vidente", "protetor"];
const front = document.querySelector(".inside .grid");
const back = document.querySelector(".outside .grid");
const printButton = document.querySelector("#print");
const repeatButton = document.querySelector("#repeat");
const message = document.querySelector("#status");
const selects = [];
let revision = 0;

for (let i = 1; i <= 4; i++) {
  const card = document.querySelector("#card").content.cloneNode(true);
  const select = card.querySelector("select");
  select.id = "role-" + i;
  card.querySelector("span").textContent = "Cartão " + i;
  for (const [slug, name] of roles) select.add(new Option(name, slug));
  select.addEventListener("change", () => prepare(selects.map(item => item.value)));
  selects.push(select);
  front.append(card);

  const slot = document.createElement("div");
  slot.className = "slot";
  const cover = new Image();
  cover.alt = "";
  cover.src = "cover.svg";
  slot.append(cover);
  back.append(slot);
}

function setStatus(text) {
  message.textContent = text;
  message.hidden = !text;
  printButton.disabled = Boolean(text);
  // This gate also covers the browser's own print shortcut.
  document.body.classList.toggle("ready", !text);
}

async function prepare(ids) {
  const current = ++revision;
  setStatus("A preparar os cartões…");
  const url = new URL(location.href);
  url.search = "?roles=" + ids.join(",");
  if (url.href !== location.href) {
    try {
      history.replaceState(null, "", url);
    } catch {
      // Some browsers restrict changing a local file's query via history.
      location.replace(url);
      return;
    }
  }

  front.hidden = false;
  repeatButton.disabled = false;
  selects.forEach((select, i) => {
    select.value = ids[i];
    const image = select.closest(".slot").querySelector("img");
    image.alt = roles.get(ids[i]);
    image.src = "roles/" + ids[i] + ".svg";
  });

  // An old decode may finish after a subsequent selection.
  try {
    await Promise.all([...document.querySelectorAll(".side img")].map(image => image.decode()));
    if (revision === current) setStatus("");
  } catch {
    if (revision === current) {
      setStatus("Não foi possível carregar todos os cartões. Confirma os ficheiros das personagens e da capa antes de imprimir.");
    }
  }
}

printButton.addEventListener("click", () => window.print());
repeatButton.addEventListener("click", () => prepare(Array(4).fill(selects[0].value)));
document.querySelector("#reset").addEventListener("click", () => prepare(defaults));

const query = new URLSearchParams(location.search);
// Keep saved four-card sheets from before the Portuguese rename usable.
const initial = query.has("roles")
  ? query.get("roles").split(",").map(id => id === "bruxa" ? "feiticeira" : id)
  : defaults;
if ([...query.keys()].some(key => key !== "roles") || query.getAll("roles").length > 1 ||
    initial.length !== 4 || initial.some(id => !roles.has(id))) {
  front.hidden = true;
  setStatus("O endereço não indica quatro personagens válidas. Escolhe «Repor» para começar com os quatro cartões iniciais.");
} else {
  prepare(initial);
}
