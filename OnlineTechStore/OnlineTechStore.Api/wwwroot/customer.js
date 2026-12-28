"use strict";
const el = id => document.getElementById(id);
const price = n => n.toLocaleString("en-US", {minimumFractionDigits:2, maximumFractionDigits:2});
const utc = value => new Date(value).toISOString().replace("T"," ").slice(0,19) + " UTC";
let customer = null, products = [], busy = false;
const cart = new Map();

function node(tag, text, style) {
    const element = document.createElement(tag);
    if (text != null) element.textContent = text;
    if (style) element.className = style;
    return element;
}
function row(...children) {
    const box = node("div", null, "row");
    box.append(...children);
    return box;
}
function action(text, fn, style) {
    const button = node("button", text, style);
    button.type = "button";
    button.onclick = fn;
    return button;
}
function notify(text, error = false) {
    const box = el("message");
    box.textContent = text;
    box.hidden = !text;
    box.className = error ? "error" : "";
    if (text) box.focus();
}
async function run(task) {
    if (busy) return;
    busy = true;
    document.querySelector("main").inert = true;
    document.querySelector("header").inert = true;
    notify("");
    try { await task(); }
    catch (error) {
        if ([401,403].includes(error.status)) disconnect();
        notify(error.message, true);
    } finally {
        document.querySelector("main").inert = false;
        document.querySelector("header").inert = false;
        busy = false;
        if (!el("message").hidden) el("message").focus();
    }
}
async function api(path, body, id = customer) {
    const headers = {};
    if (id != null) headers["X-User-Id"] = String(id);
    if (body) headers["Content-Type"] = "application/json";
    let response, raw;
    try {
        response = await fetch("/api/" + path, {
            headers, method:body ? "POST" : "GET", body:JSON.stringify(body),
            cache:"no-store", signal:AbortSignal.timeout(20000)
        });
        raw = await response.text();
    } catch {
        throw new Error(body ? "Could not confirm the result. Check purchases before retrying." :
            "Cannot reach the store. Check the connection and refresh.");
    }
    let data;
    try { data = JSON.parse(raw); } catch { data = null; }
    if (!response.ok) {
        const fallback = {400:"Check the submitted values.",401:"Check your demo customer ID.",
            403:"This action requires the correct customer account.",404:"Record not found.",
            409:"The record changed. Refresh before trying again."};
        const plain = response.headers.get("content-type")?.includes("text/plain") && raw.length < 250 ? raw : "";
        const message = response.status >= 500 ? "Store error. Refresh before retrying." :
            data?.error || data?.message || Object.values(data?.errors || {}).flat().join(" ") ||
            plain || (typeof data === "string" && data) || fallback[response.status] || "Request failed.";
        throw Object.assign(new Error(response.status + " · " + message), {status:response.status});
    }
    if (data == null) throw new Error("Unexpected response. Refresh purchases before retrying.");
    return data;
}
function view(history) {
    el("orders").hidden = !history;
    el("catalogue").hidden = history;
    el("shop").setAttribute("aria-pressed", String(!history));
    el("history").setAttribute("aria-pressed", String(history));
}
function session() {
    el("identity").hidden = !!customer;
    el("session").hidden = !customer;
    el("name").textContent = customer ? "Customer #" + customer : "";
    basket();
}
function disconnect() {
    customer = null;
    cart.clear();
    el("user").value = "";
    el("lines").replaceChildren();
    session();
    view(false);
}
el("leave").onclick = () => run(disconnect);
el("identity").onsubmit = event => {
    event.preventDefault();
    run(async () => {
        const id = Number(el("user").value);
        const lines = await api("orders/mine/items", undefined, id);
        customer = id;
        session();
        notify("Connected as customer #" + id + " · " + lines.length + " purchased item lines.");
    });
};

function illustration(category) {
    const laptop = category === "Laptops", phone = category === "Smartphones";
    const box = node("div", null, "art " + (phone ? "phone" : laptop ? "" : "extra"));
    box.setAttribute("aria-hidden","true");
    const svg = document.createElementNS("http://www.w3.org/2000/svg","svg");
    svg.setAttribute("viewBox","0 0 130 84");
    svg.setAttribute("width","128");
    const path = document.createElementNS(svg.namespaceURI,"path");
    path.setAttribute("d", laptop ?
        "M20 60V13Q20 9 24 9H106Q110 9 110 13V60Z M8 65H122L114 72H16Z M49 46L71 24M63 46L76 33" :
        phone ? "M51 4H79Q85 4 85 10V74Q85 80 79 80H51Q45 80 45 74V10Q45 4 51 4Z M61 10H69M61 73H69M54 49L73 30M66 48L75 39" :
        "M42 55V42A23 23 0 0 1 88 42V55M32 51V42A33 33 0 0 1 98 42V51 M42 43H34Q26 43 26 51V60Q26 68 34 68H42Z M88 43H96Q104 43 104 51V60Q104 68 96 68H88Z");
    for (const [key,value] of Object.entries({stroke:"currentColor","stroke-width":"3",fill:"none","stroke-linejoin":"round","stroke-linecap":"round"})) path.setAttribute(key,value);
    svg.append(path);
    box.append(svg);
    return box;
}
function displayProducts() {
    const list = el("products");
    list.replaceChildren();
    for (const p of products) {
        if (el("filter").value && p.categoryName !== el("filter").value) continue;
        const card = node("article");
        const qty = node("input");
        qty.type = "number";
        qty.min = "1";
        qty.value = "1";
        qty.required = true;
        qty.setAttribute("aria-label","Quantity for " + p.name);
        const add = action("Add to basket", () => {
            if (!qty.reportValidity()) return;
            const amount = (cart.get(p.id) || 0) + qty.valueAsNumber;
            if (amount > p.stockQuantity) return notify("Only " + p.stockQuantity + " available, including any already in your basket.", true);
            cart.set(p.id, amount);
            basket();
            notify(p.name + " added. Quantity in basket: " + amount + ".");
        });
        add.disabled = qty.disabled = p.stockQuantity <= 0;
        card.append(illustration(p.categoryName), row(node("span",p.categoryName,"tag"),
            node("span",p.stockQuantity ? p.stockQuantity + " in stock" : "Out of stock",p.stockQuantity ? "stock" : "tag")),
            node("h3",p.name),node("div",price(p.price),"price"),row(qty,add));
        list.append(card);
    }
    if (!list.childElementCount) list.append(node("p","No products available."));
}
function basket() {
    let count = 0, cents = 0, valid = true;
    const list = el("basket");
    list.replaceChildren();
    for (const [id,qty] of cart) {
        const product = products.find(p => p.id === id);
        const entry = node("div");
        entry.append(node("strong",product?.name || "Unavailable product #" + id));
        if (!product || qty > product.stockQuantity) {
            valid = false;
            entry.append(node("p","Stock changed. Remove this item and select again.","error"));
        }
        const total = Math.round((product?.price || 0)*100)*qty;
        cents += total;
        count += qty;
        entry.append(row(node("span",qty + " × " + price(product?.price || 0)),
            action("Remove", () => { cart.delete(id); basket(); notify(""); }, "light")));
        list.append(entry);
    }
    if (!count) list.append(node("small","Your basket is empty."));
    if (!customer) list.append(node("small","Connect with a demo customer ID to check out."));
    el("count").textContent = count;
    el("sum").textContent = price(cents / 100);
    el("checkout").disabled = !count || !customer || !valid;
}
async function catalogue() {
    const items = await api("Products", undefined, null);
    const filter = el("filter"), previous = filter.value;
    const categories = [...new Set(items.map(p => p.categoryName))];
    filter.replaceChildren(new Option("All categories",""), ...categories.map(c => new Option(c,c)));
    if (categories.includes(previous)) filter.value = previous;
    products = items;
    displayProducts();
    basket();
}
el("filter").onchange = displayProducts;
el("checkout").onclick = () => run(async () => {
    const items = Array.from(cart, ([productId,quantity]) => ({productId,quantity}));
    const result = await api("Orders",{customerId:customer,items});
    cart.clear();
    basket();
    const receipt = "Order #" + result.orderId + " placed. See Purchases & returns.";
    try { await catalogue(); }
    catch { return notify(receipt + " Refresh the catalogue to update stock.",true); }
    notify(receipt);
});

function requestForm(card, line) {
    const form = node("form");
    const reason = node("textarea");
    reason.required = true;
    reason.maxLength = 500;
    reason.placeholder = "Reason for return";
    reason.setAttribute("aria-label","Reason for returning " + line.productName);
    form.append(reason,node("button","Request return"));
    form.onsubmit = event => {
        event.preventDefault();
        run(async () => {
            if (!reason.value.trim()) return notify("Enter a reason for the return.",true);
            const result = await api("returns",{orderItemId:line.orderItemId,reason:reason.value.trim()});
            form.remove();
            card.append(node("strong","Return #" + result.returnId + " · " + result.status));
            const receipt = "Return #" + result.returnId + " submitted.";
            try { await purchases(); }
            catch (error) {
                if ([401,403].includes(error.status)) disconnect();
                return notify(receipt + " Refresh to check its status. " + error.message,true);
            }
            notify(receipt);
        });
    };
    card.append(form);
}
async function showStatus(card,id) {
    try {
        const info = await api("returns/" + id);
        card.append(node("strong","Return #" + id + " · " + info.status,"notice"),
            node("small","Last updated " + utc(info.updatedAt)));
        if (info.rejectionReason) card.append(node("p","Rejection reason: " + info.rejectionReason));
    } catch (error) {
        if ([401,403].includes(error.status)) throw error;
        card.append(node("p","Return #" + id + " · " + error.message,"error"));
    }
}
async function purchases() {
    if (!customer) return notify("Connect with a demo customer ID to see purchases.",true);
    const lines = await api("orders/mine/items");
    const list = el("lines");
    list.replaceChildren();
    view(true);
    if (!lines.length) list.append(node("p","No purchases yet."));
    const statuses = [];
    for (const line of lines) {
        const card = node("article");
        card.append(row(node("strong","Order #" + line.orderId),node("span",line.orderStatus,"tag")),
            node("h3",line.productName),node("p","Item #" + line.orderItemId + " · " + line.quantity + " × " + price(line.unitPrice)));
        if (line.deliveredAt) card.append(node("small","Delivered " + utc(line.deliveredAt)));
        if (line.returnId) statuses.push(showStatus(card,line.returnId));
        else if (line.orderStatus === "Delivered") requestForm(card,line);
        else card.append(node("small","Returns are available after delivery."));
        list.append(card);
    }
    await Promise.all(statuses);
}
el("shop").onclick = () => run(async () => { view(false); await catalogue(); });
el("history").onclick = () => run(purchases);
el("refresh").onclick = () => run(el("orders").hidden ? catalogue : purchases);
session();
run(catalogue);
