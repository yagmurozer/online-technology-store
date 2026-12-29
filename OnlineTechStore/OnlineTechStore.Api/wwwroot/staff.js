"use strict";
(() => {
    const app = window.otsApp;
    if (!app) return;

    const { el, node, row, action, price, utc, notify, run, api, getStaffId } = app;

    function requireStaffId() {
        const id = getStaffId();
        if (!id) throw new Error("Sign in with a Staff account to continue.");
        return id;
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

    async function handleConflictRefresh(error, refreshProducts = false) {
        if (error.status !== 409) throw error;
        try {
            if (refreshProducts) {
                await Promise.all([loadReturns(), loadStaffProducts()]);
            } else {
                await loadReturns();
            }
        } catch {
            notify(error.message + " Refresh failed. Use Refresh.", true);
            return;
        }
        notify(error.message + " Returns queue refreshed.", true);
    }

    function buildRequestedActions(card, item) {
        const approveBtn = action("Approve return", () => run(async () => {
            const staffId = requireStaffId();
            try {
                const result = await api(
                    "returns/" + item.returnId + "/decision",
                    { decision: "approve" },
                    staffId,
                    "POST"
                );
                await loadReturns();
                notify("Return #" + result.returnId + " approved. Ready for completion.");
            } catch (error) {
                await handleConflictRefresh(error);
            }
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
                try {
                    const result = await api(
                        "returns/" + item.returnId + "/decision",
                        { decision: "reject", rejectionReason: trimmed },
                        staffId,
                        "POST"
                    );
                    await loadReturns();
                    notify("Return #" + result.returnId + " rejected.");
                } catch (error) {
                    await handleConflictRefresh(error);
                }
            });
        };

        card.append(rejectForm);
    }

    function buildApprovedActions(card, item) {
        const completeForm = node("form", null, "staff-form staff-divider");
        completeForm.noValidate = true;

        const selectId = "restock-choice-" + item.returnId;
        const label = node("label", "Restock eligible (required)");
        label.htmlFor = selectId;

        const choice = node("select");
        choice.id = selectId;
        choice.required = true;
        choice.append(
            new Option("Select Yes or No...", ""),
            new Option("Yes — restore units to stock", "true"),
            new Option("No — do not restore stock", "false")
        );

        const completeBtn = node("button", "Complete return");
        completeBtn.type = "submit";

        completeForm.append(label, choice, completeBtn);
        completeForm.onsubmit = event => {
            event.preventDefault();
            const selected = choice.value;
            if (selected !== "true" && selected !== "false") {
                notify("Select Yes or No for restock eligibility before completing return #" + item.returnId + ".", true);
                choice.focus();
                return;
            }
            const restockEligible = selected === "true";

            run(async () => {
                const staffId = requireStaffId();
                try {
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
                } catch (error) {
                    await handleConflictRefresh(error, true);
                }
            });
        };

        card.append(completeForm);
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
                const result = await api("Orders/" + orderId + "/deliver", undefined, staffId, "POST");
                el("deliver-order-id").value = "";
                renderReceipt(
                    "delivery-result",
                    "Order #" + result.orderId + " · " + result.status,
                    "notice status-completed",
                    ["Delivered at: " + utc(result.deliveredAt)]
                );
                notify("Order #" + result.orderId + " marked as Delivered at " + utc(result.deliveredAt) + ".");
            } catch (error) {
                if (error.status === 409 && error.data?.alreadyDelivered && error.data?.deliveredAt) {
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
        if (!el("prod-price").validity.valid) {
            notify(
                "Product price must be at least 0.01 and have at most two decimal places.",
                true
            );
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

    app.refreshStaff = async () => {
        await Promise.all([loadReturns(), loadStaffProducts()]);
    };

    app.resetStaff = () => {
        clearReceipt("completion-receipt");
        clearReceipt("delivery-result");
        el("staff-products").replaceChildren();
        el("deliver-form").reset();
        el("create-product-form").reset();
    };
})();
