export function printOrder(url) {
    return new Promise((resolve, reject) => {
        const frame = document.createElement("iframe");
        frame.hidden = true;
        frame.title = "Печатная форма складского ордера";
        frame.addEventListener("load", () => {
            const printWindow = frame.contentWindow;
            if (!printWindow || !frame.contentDocument?.getElementById("print")) {
                frame.remove();
                reject(new Error("Не удалось загрузить печатную форму ордера."));
                return;
            }

            printWindow.addEventListener("afterprint", () => frame.remove(), { once: true });
            resolve();
            setTimeout(() => printWindow.print(), 0);
        }, { once: true });
        frame.src = url;
        document.body.appendChild(frame);
    });
}
