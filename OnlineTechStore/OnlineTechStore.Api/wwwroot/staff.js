"use strict";
(() => {
    const app = window.otsApp;
    if (!app) return;

    const { el, node, row, action, price, utc, notify, run, api, getStaffId } = app;
    let activeTab = "returns";

    function requireStaffId() {
        const id = getStaffId();
        if (!id) throw new Error("Sign in with a Staff account to continue.");
        return id;
    }

    function setTab(tab) {
        activeTab = tab;
        const panels = {
            returns: ["staff-tab-returns", "staff-panel-returns"],
            delivery: ["staff-tab-delivery", "staff-panel-delivery"],
            products: ["staff-tab-products", "staff-panel-products"]
        };
        for (const [key, [tabId, panelId]] of Object.entries(panels)) {
            const active = key === tab;
            el(tabId).setAttribute("aria-pressed", String(active));
            el(panelId).hidden = !active;
        }
    }

    function renderReceipt(containerId, headingText, badgeClass, lines) {
        const box = el(containerId);
        box.replaceChildren();
        box.append(node("strong", headingText, badgeClass));
        for (const line of lines) box.append(node("p", line));
        box.hidden = false;
    }

    function clearReceipt(containerId) {
        const box = el(containerId);
        box.replaceChildren();
        box.hidden = true;
    }

    function buildRequestedActions(card, item) {
        const approveBtn = action("Approve return", () => run(async () => {
            const staffId = requireStaffId();
            const result = await api(
                "returns/" + item.returnId + "/decision",
                { decision: "approve", rejectionReason: null },
                staffId,
                "POST"
            );
            await loadReturns();
            notify("Return #" + result.returnId + " approved. Ready for completion.");
        }));

        card.append(row(approveBtn));

        const rejectForm = node("form", null, "staff-form staff-divider");
        rejectForm.noValidate = true;

        const label = node("label", "Rejection reason (required)");
        const reasonId = "reject-reason-" + item.returnId;
        label.htmlFor = reasonId;

        const reason = node("textarea");
        reason.id = reasonId;
        reason.required = true;
        reason.maxLength = 500;
        reason.placeholder = "Explain why this return is rejected";

        const rejectBtn = node("button", "Reject return", "danger");
        rejectBtn.type = "submit";

        rejectForm.append(label, reason, rejectBtn);
        rejectForm.onsubmit = event => {
            event.preventDefault();
            const trimmed = reason.value.trim();
            if (!trimmed) {
                notify("Enter a rejection reason before rejecting return #" + item.returnId + ".", true);
                reason.focus();
                return;
            }
            run(async () => {
                const staffId = requireStaffId();
                const result = await api(
                    "returns/" + item.returnId + "/decision",
                    { decision: "reject", rejectionReason: trimmed },
                    staffId,
                    "POST"
                );
                await loadReturns();
                notify("Return #" + result.returnId + " rejected.");
            });
        };

        card.append(rejectForm);
    }

    function buildApprovedActions(card, item) {
        const section = node("div", null, "staff-divider");
        section.append(node("p", "Complete approved return and record restock eligibility:", "staff-meta"));

        async function completeReturn(restockEligible) {
            const staffId = requireStaffId();
            const receipt = await api(
                "returns/" + item.returnId + "/complete",
                { restockEligible },
                staffId,
                "POST"
            );
            renderReceipt(
                "completion-receipt",
                "Return #" + receipt.returnId + " · " + receipt.status,
                "notice status-completed",
                [
                    "Product: " + item.productName,
                    "Restock eligible: " + (receipt.restockEligible ? "Yes" : "No"),
                    "Restored quantity: +" + receipt.restoredQuantity,
                    "Resulting product stock: " + receipt.stockQuantity,
                    "Completed at: " + utc(receipt.completedAt)
                ]
            );
            await Promise.all([loadReturns(), loadStaffProducts()]);
            notify(
                "Return #" + receipt.returnId + " completed. Restored: +" + receipt.restoredQuantity +
                " · Resulting stock: " + receipt.stockQuantity + "."
            );
        }

        const actions = node("div", null, "staff-actions");
        actions.append(
            action("Complete & restock", () => run(() => completeReturn(true))),
            action("Complete (no restock)", () => run(() => completeReturn(false)), "light")
        );
        section.append(actions);
        card.append(section);
    }

    async function loadReturns() {
        const staffId = requireStaffId();
        const items = await api("returns/actionable", undefined, staffId, "GET");
        const queue = el("queue");
        queue.replaceChildren();

        if (!items.length) {
            queue.append(node("p", "No return requests are currently awaiting staff action."));
            return;
        }

        for (const item of items) {
            const card = node("article");
            const statusClass = "notice status-" + item.status.toLowerCase();
            card.append(
                row(
                    node("strong", "Return #" + item.returnId),
                    node("span", item.status, statusClass)
                ),
                node("h3", item.productName),
                node("p", "Order item #" + item.orderItemId + " · Quantity: " + item.quantity, "staff-meta"),
                node("p", "Customer reason: " + item.reason)
            );

            if (item.status === "Requested") {
                buildRequestedActions(card, item);
            } else if (item.status === "Approved") {
                buildApprovedActions(card, item);
            }

            queue.append(card);
        }
    }

    function populateCategories(items) {
        const select = el("prod-category");
        const fallbackWrap = el("prod-category-fallback-wrap");
        const previous = select.value;

        const byId = new Map();
        for (const item of items) {
            if (!byId.has(item.categoryId)) {
                byId.set(item.categoryId, item.categoryName);
            }
        }
        const entries = Array.from(byId.entries()).sort((a, b) => a[0] - b[0]);

        if (!entries.length) {
            select.replaceChildren(new Option("No categories loaded — enter ID below", ""));
            fallbackWrap.hidden = false;
            return;
        }

        fallbackWrap.hidden = true;
        select.replaceChildren(
            new Option("Select a category", ""),
            ...entries.map(([id, name]) => new Option(name + " (#" + id + ")", String(id)))
        );
        if (byId.has(Number(previous))) select.value = previous;
    }

    function renderStaffProducts(items) {
        const grid = el("staff-products");
        grid.replaceChildren();

        if (!items.length) {
            grid.append(node("p", "No active products in the catalogue yet."));
            return;
        }

        for (const p of items) {
            const card = node("article");
            card.append(
                row(
                    node("span", p.categoryName, "tag"),
                    node("span", p.stockQuantity + " in stock", p.stockQuantity > 0 ? "stock" : "tag")
                ),
                node("h3", p.name),
                node("div", price(p.price), "price"),
                node("small", "Product #" + p.id + " · Category #" + p.categoryId)
            );
            grid.append(card);
        }
    }

    async function loadStaffProducts() {
        const items = await api("products", undefined, null, "GET");
        populateCategories(items);
        renderStaffProducts(items);
    }

    el("deliver-form").onsubmit = event => {
        event.preventDefault();
        const raw = el("deliver-order-id").value.trim();
        const orderId = Number(raw);
        if (!raw || !Number.isInteger(orderId) || orderId < 1) {
            notify("Enter a valid positive order ID to mark as delivered.", true);
            el("deliver-order-id").focus();
            return;
        }

        run(async () => {
            const staffId = requireStaffId();
            try {
                const result = await api("orders/" + orderId + "/deliver", undefined, staffId, "POST");
                el("deliver-order-id").value = "";
                renderReceipt(
                    "delivery-result",
                    "Order #" + result.orderId + " · " + result.status,
                    "notice status-completed",
                    ["Delivered at: " + utc(result.deliveredAt)]
                );
                notify("Order #" + result.orderId + " marked as Delivered at " + utc(result.deliveredAt) + ".");
            } catch (error) {
                if (error.status === 409 && error.data?.deliveredAt) {
                    const preserved = utc(error.data.deliveredAt);
                    renderReceipt(
                        "delivery-result",
                        "Order #" + (error.data.orderId ?? orderId) + " · Already delivered",
                        "notice status-requested",
                        ["Original delivery timestamp preserved: " + preserved]
                    );
                    notify(
                        "409 · Order #" + (error.data.orderId ?? orderId) +
                        " was already delivered at " + preserved + ". Original timestamp preserved.",
                        true
                    );
                    return;
                }
                clearReceipt("delivery-result");
                throw error;
            }
        });
    };

    el("create-product-form").onsubmit = event => {
        event.preventDefault();
        const name = el("prod-name").value.trim();
        const priceVal = Number(el("prod-price").value);
        const stockRaw = el("prod-stock").value.trim();
        const stockVal = Number(stockRaw);
        const categoryVal = Number(
            el("prod-category-fallback-wrap").hidden
                ? el("prod-category").value
                : el("prod-category-fallback").value
        );

        if (!name) {
            notify("Product name is required.", true);
            el("prod-name").focus();
            return;
        }
        if (!Number.isFinite(priceVal) || priceVal <= 0) {
            notify("Product price must be greater than zero.", true);
            el("prod-price").focus();
            return;
        }
        if (!stockRaw || !Number.isInteger(stockVal) || stockVal < 0) {
            notify("Initial stock quantity must be zero or a positive whole number.", true);
            el("prod-stock").focus();
            return;
        }
        if (!Number.isInteger(categoryVal) || categoryVal < 1) {
            notify("Select a valid category before creating the product.", true);
            (el("prod-category-fallback-wrap").hidden ? el("prod-category") : el("prod-category-fallback")).focus();
            return;
        }

        run(async () => {
            const staffId = requireStaffId();
            const created = await api(
                "products",
                {
                    name,
                    price: priceVal,
                    stockQuantity: stockVal,
                    categoryId: categoryVal
                },
                staffId,
                "POST"
            );
            el("prod-name").value = "";
            el("prod-price").value = "";
            el("prod-stock").value = "";
            await loadStaffProducts();
            notify(
                "Product #" + created.id + " \"" + created.name + "\" created in " +
                created.categoryName + " (stock: " + created.stockQuantity + ")."
            );
        });
    };

    el("staff-tab-returns").onclick = () => run(async () => {
        setTab("returns");
        await loadReturns();
    });
    el("staff-tab-delivery").onclick = () => run(async () => {
        setTab("delivery");
    });
    el("staff-tab-products").onclick = () => run(async () => {
        setTab("products");
        await loadStaffProducts();
    });

    el("reload").onclick = () => run(async () => {
        if (activeTab === "returns") {
            await loadReturns();
            notify("Returns queue refreshed.");
        } else if (activeTab === "products") {
            await loadStaffProducts();
            notify("Catalogue and stock refreshed.");
        } else {
            await Promise.all([loadReturns(), loadStaffProducts()]);
            notify("Staff workspace refreshed.");
        }
    });

    app.onStaffEnter = async () => {
        setTab("returns");
        clearReceipt("completion-receipt");
        clearReceipt("delivery-result");
        await Promise.all([loadReturns(), loadStaffProducts()]);
    };

    app.onStaffReset = () => {
        setTab("returns");
        clearReceipt("completion-receipt");
        clearReceipt("delivery-result");
        el("staff-products").replaceChildren();
        el("deliver-form").reset();
        el("create-product-form").reset();
    };
})();
