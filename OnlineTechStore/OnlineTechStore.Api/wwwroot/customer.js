"use strict";
const el = id => document.getElementById(id);
const price = n => n.toLocaleString("tr-TR", { style: "currency", currency: "TRY", minimumFractionDigits: 2, maximumFractionDigits: 2 });
const utc = value => new Date(value).toISOString().replace("T", " ").slice(0, 19) + " UTC";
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
        if ([401, 403].includes(error.status)) disconnect();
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
            headers, method: body ? "POST" : "GET", body: JSON.stringify(body),
            cache: "no-store", signal: AbortSignal.timeout(20000)
        });
        raw = await response.text();
    } catch {
        if (path === "demo/login") throw new Error("Cannot reach the store. Try signing in again.");
        throw new Error(body ? "Could not confirm the result. Check purchases before retrying." :
            "Cannot reach the store. Check the connection and refresh.");
    }
    let data;
    try { data = JSON.parse(raw); } catch { data = null; }
    if (!response.ok) {
        const fallback = {
            400: "Check the submitted values.", 401: "Sign in with a demo account.",
            403: "This action requires the correct customer account.", 404: "Record not found.",
            409: "The record changed. Refresh before trying again."
        };
        const plain = response.headers.get("content-type")?.includes("text/plain") && raw.length < 250 ? raw : "";
        const message = response.status >= 500 ? "Store error. Refresh before retrying." :
            data?.error || data?.message || Object.values(data?.errors || {}).flat().join(" ") ||
            plain || (typeof data === "string" && data) || fallback[response.status] || "Request failed.";
        throw Object.assign(new Error(response.status + " · " + message), { status: response.status });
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
let staffId = null;
function showAccount(account) {
    const isStaff = account?.role === "Staff";
    customer = account?.role === "Customer" ? account.userId : null;
    staffId = isStaff ? account.userId : null;
    el("login").hidden = !!account;
    el("session").hidden = !account;
    el("store").hidden = !customer;
    el("staff").hidden = !staffId;
    el("name").textContent = account ? account.name : "";
}
function hidePassword() {
    el("password").type = "password";
    el("reveal").textContent = "Show";
}
function disconnect() {
    showAccount(null);
    cart.clear();
    products = [];
    for (const id of ["user", "password", "search", "filter"]) el(id).value = "";
    for (const id of ["products", "lines", "queue"]) el(id).replaceChildren();
    hidePassword();
    basket();
    view(false);
}
el("reveal").onclick = () => {
    if (el("password").type === "text") return hidePassword();
    el("password").type = "text";
    el("reveal").textContent = "Hide";
};
el("leave").onclick = () => run(disconnect);

// OTS-53 can replace this read-only view with the staff workflow.
async function staffPreview() {
    const queue = el("queue");
    queue.replaceChildren();
    const items = await api("returns/actionable", undefined, staffId);
    if (!items.length) queue.append(node("p", "No returns awaiting action."));
    for (const item of items) {
        const card = node("article");
        card.append(node("span", "Return #" + item.returnId + " · " + item.status, "tag"),
            node("h3", item.productName), node("p", "Quantity: " + item.quantity), node("p", item.reason));
        queue.append(card);
    }
}
el("reload").onclick = () => run(staffPreview);
el("identity").onsubmit = event => {
    event.preventDefault();
    return run(async () => {
        const username = el("user").value.trim();
        const password = el("password").value;
        el("password").value = "";
        hidePassword();
        if (!username || !password.trim()) return notify("Enter both demo credentials.", true);
        const account = await api("demo/login", { username, password }, null);
        if (!Number.isInteger(account.userId) || account.userId < 1 ||
            !["Customer", "Staff"].includes(account.role)) throw new Error("Invalid demo account response.");
        showAccount(account);
        if (staffId) return staffPreview();
        view(false);
        await catalogue();
    });
};

function illustration(category, name) {
    const laptop = category === "Laptops", phone = category === "Smartphones";
    const box = node("div", null, "art " + (phone ? "phone" : laptop ? "" : "extra"));
    box.setAttribute("aria-hidden", "true");
    const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("viewBox", "0 0 200 140");
    function shape(kind, attrs) {
        const part = document.createElementNS(svg.namespaceURI, kind);
        for (const [key, val] of Object.entries(attrs)) part.setAttribute(key, val);
        svg.append(part);
    }
    const rect = (x, y, width, height, rx, fill) => shape("rect", { x, y, width, height, rx, fill });
    const circle = (cx, cy, r, fill) => shape("circle", { cx, cy, r, fill });
    const path = (d, fill) => shape("path", { d, fill });
    const dark = "#132637", metal = "#718699", silver = "#d8e3e9";
    const accent = /workstation|pixel/i.test(name) ? "#aa94f4" : "#54e4c9";
    shape("ellipse", { cx: 100, cy: 120, rx: 73, ry: 6, fill: "#162943", opacity: 0.12 });
    if (laptop) {
        rect(26, 22, 148, 92, 6, dark);
        rect(31, 27, 138, 81, 2, "#254499");
        path("M31 88 Q70 1 109 63 T169 45V108H31Z", accent);
        path("M31 99 Q76 34 106 83 T169 72V108H31Z", "#13698e");
        path("M31 108 Q79 70 104 95 T169 89V108Z", dark);
        path("M11 113H189L181 120H19Z", metal);
        rect(11, 112, 178, 4, 2, silver);
        rect(84, 112, 32, 3, 1, metal);
    } else if (phone) {
        rect(47, 20, 55, 100, 8, metal);
        rect(49, 21, 52, 98, 8, accent);
        for (const y of [33, 48]) circle(60, y, 6, dark);
        rect(87, 9, 61, 112, 10, dark);
        rect(90, 12, 55, 106, 8, "#284598");
        circle(117, 59, 26, accent);
        circle(117, 78, 26, "#166a85");
        rect(108, 15, 19, 4, 2, dark);
        rect(106, 112, 22, 2, 1, silver);
    } else if (/keyboard/i.test(name)) {
        rect(8, 37, 184, 71, 7, dark);
        for (let y = 0; y < 4; y++) for (let x = 0; x < 12; x++)
            rect(14 + x * 14.5, 43 + y * 12, 12, 10, 2, (x + y) % 7 === 0 ? accent : silver);
        rect(54, 92, 90, 10, 3, metal);
    } else if (/hub|usb/i.test(name)) {
        path("M46 67C-8 24 99 16 132 30L132 37C96 24 9 32 51 62Z", dark);
        rect(124, 24, 28, 18, 4, dark);
        rect(151, 27, 14, 12, 2, metal);
        rect(33, 59, 137, 46, 10, dark);
        rect(33, 53, 137, 38, 9, metal);
        for (let x = 49; x < 150; x += 32) rect(x, 94, 19, 5, 1, silver);
        circle(152, 71, 3, accent);
    } else {
        path("M39 44L100 17L161 44L100 73Z", metal);
        path("M39 48L98 77V124L39 94Z", dark);
        path("M102 77L161 48V94L102 124Z", "#366773");
    }
    box.append(svg);
    return box;
}
function displayProducts() {
    const list = el("products");
    list.replaceChildren();
    for (const p of products) {
        if (el("filter").value && p.categoryName !== el("filter").value) continue;
        if (!p.name.toLowerCase().includes(el("search").value.trim().toLowerCase())) continue;
        const card = node("article");
        const qty = node("input");
        qty.type = "number";
        qty.min = "1";
        qty.value = "1";
        qty.required = true;
        qty.setAttribute("aria-label", "Quantity for " + p.name);
        const add = action("Add to basket", () => {
            if (!qty.reportValidity()) return;
            const amount = (cart.get(p.id) || 0) + qty.valueAsNumber;
            if (amount > p.stockQuantity) return notify("Only " + p.stockQuantity + " available, including any already in your basket.", true);
            cart.set(p.id, amount);
            basket();
            notify(p.name + " added. Quantity in basket: " + amount + ".");
        });
        add.disabled = qty.disabled = p.stockQuantity <= 0;
        card.append(illustration(p.categoryName, p.name), row(node("span", p.categoryName, "tag"),
            node("span", p.stockQuantity ? p.stockQuantity + " in stock" : "Out of stock", p.stockQuantity ? "stock" : "tag")),
            node("h3", p.name), node("div", price(p.price), "price"), row(qty, add));
        list.append(card);
    }
    if (!list.childElementCount) list.append(node("p", "No matching products. Try adjusting your filters."));
}
function basket() {
    let count = 0, cents = 0, valid = true;
    const list = el("basket");
    list.replaceChildren();
    for (const [id, qty] of cart) {
        const product = products.find(p => p.id === id);
        const entry = node("div");
        entry.append(node("strong", product?.name || "Unavailable product #" + id));
        if (!product || qty > product.stockQuantity) {
            valid = false;
            entry.append(node("p", "Stock changed. Remove this item and select again.", "error"));
        }
        const total = Math.round((product?.price || 0) * 100) * qty;
        cents += total;
        count += qty;
        entry.append(row(node("span", qty + " × " + price(product?.price || 0)),
            action("Remove", () => { cart.delete(id); basket(); notify(""); }, "light")));
        list.append(entry);
    }
    if (!count) list.append(node("small", "Your basket is empty."));
    if (!customer) list.append(node("small", "Sign in to check out."));
    el("count").textContent = count;
    el("sum").textContent = price(cents / 100);
    el("checkout").disabled = !count || !customer || !valid;
}
async function catalogue() {
    const items = await api("Products", undefined, null);
    const filter = el("filter"), previous = filter.value;
    const categories = [...new Set(items.map(p => p.categoryName))];
    filter.replaceChildren(new Option("All categories", ""), ...categories.map(c => new Option(c, c)));
    if (categories.includes(previous)) filter.value = previous;
    products = items;
    displayProducts();
    basket();
}
el("search").oninput = displayProducts;
el("filter").onchange = displayProducts;
el("checkout").onclick = () => run(async () => {
    const items = Array.from(cart, ([productId, quantity]) => ({ productId, quantity }));
    let result;
    try {
        result = await api("Orders", { customerId: customer, items });
    } catch (error) {
        if (![400, 409].includes(error.status)) throw error;
        try { await catalogue(); }
        catch { return notify(error.message + " Stock refresh failed. Use Refresh.", true); }
        return notify(error.message + " Stock refreshed. Review your basket.", true);
    }
    cart.clear();
    basket();
    const receipt = "Order #" + result.orderId + " placed. See Purchases & returns.";
    try { await catalogue(); }
    catch { return notify(receipt + " Refresh the catalogue to update stock.", true); }
    notify(receipt);
});

function requestForm(card, line) {
    const form = node("form");
    const reason = node("textarea");
    reason.required = true;
    reason.maxLength = 500;
    reason.placeholder = "Reason for return";
    reason.setAttribute("aria-label", "Reason for returning " + line.productName);
    form.append(reason, node("button", "Request return"));
    form.onsubmit = event => {
        event.preventDefault();
        run(async () => {
            if (!reason.value.trim()) return notify("Enter a reason for the return.", true);
            const result = await api("returns", { orderItemId: line.orderItemId, reason: reason.value.trim() });
            form.remove();
            card.append(node("strong", "Return #" + result.returnId + " · " + result.status));
            const receipt = "Return #" + result.returnId + " submitted.";
            try { await purchases(); }
            catch (error) {
                if ([401, 403].includes(error.status)) disconnect();
                return notify(receipt + " Refresh to check its status. " + error.message, true);
            }
            notify(receipt);
        });
    };
    card.append(form);
}
async function showStatus(card, id) {
    try {
        const info = await api("returns/" + id);
        card.append(
            node("strong", "Return #" + id + " · " + info.status,
                "notice status-" + info.status.toLowerCase()),
            node("small", "Last updated " + utc(info.updatedAt))
        );
        if (info.rejectionReason) card.append(node("p", "Rejection reason: " + info.rejectionReason));
    } catch (error) {
        if ([401, 403].includes(error.status)) throw error;
        card.append(node("p", "Return #" + id + " · " + error.message, "error"));
    }
}
async function purchases() {
    if (!customer) return notify("Sign in to see purchases.", true);
    const lines = await api("orders/mine/items");
    const list = el("lines");
    list.replaceChildren();
    view(true);
    if (!lines.length) list.append(node("p", "No purchases yet."));
    const statuses = [];
    for (const line of lines) {
        const card = node("article");
        card.append(row(node("strong", "Order #" + line.orderId), node("span", line.orderStatus, "tag")),
            node("h3", line.productName), node("p", "Item #" + line.orderItemId + " · " + line.quantity + " × " + price(line.unitPrice)));
        if (line.deliveredAt) card.append(node("small", "Delivered " + utc(line.deliveredAt)));
        if (line.returnId) statuses.push(showStatus(card, line.returnId));
        else if (line.orderStatus === "Delivered") requestForm(card, line);
        else card.append(node("small", "Returns are available after delivery."));
        list.append(card);
    }
    await Promise.all(statuses);
}
el("shop").onclick = () => run(async () => { view(false); await catalogue(); });
el("history").onclick = () => run(purchases);
el("refresh").onclick = () => run(el("orders").hidden ? catalogue : purchases);
disconnect();
