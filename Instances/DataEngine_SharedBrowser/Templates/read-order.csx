// Step 1: open the order page, report what it shows (a response column judges it), and type a note. The browser stays open: this step shares it.
await page.GotoAsync("http://127.0.0.1:8130/shop?order=_orderid_");
await Capture("orderId", await page.Locator("#order-id").InnerTextAsync(), page.Locator("#order-id"));
await Capture("total", await page.Locator("#total").InnerTextAsync(), page.Locator("#total"));
await page.Locator("#note").FillAsync("written in step 1");
