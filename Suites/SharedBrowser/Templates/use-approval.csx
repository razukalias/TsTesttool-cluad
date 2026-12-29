// Step 3: works in the browser of step 1, on the same page: the note typed there is still in the field.
await page.Locator("#code").FillAsync("_approvalCode_");
await page.GetByRole(AriaRole.Button, new() { Name = "Approve" }).ClickAsync();
await Capture("result", await page.Locator("#result").InnerTextAsync(), page.Locator("#result"));
await Capture("note", await page.Locator("#note").InputValueAsync(), page.Locator("#note"));
