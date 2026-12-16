// stamps: new case card → save → new sub case card → save. Every row types its own owner (the owner column).
await page.GotoAsync("http://127.0.0.1:8150/smart/stamps/case_new.asp");
await page.Locator("#owner").FillAsync(Runtime.Text("owner"));
await page.Locator("#title").FillAsync("Leak at " + Runtime.Text("owner"));
if (await page.Locator("#who").CountAsync() > 0) await page.Locator("#who").FillAsync(System.Environment.UserName);
// tst-name: Save case
await page.Locator("#save").ClickAsync();
await page.Locator("#sub").ClickAsync();
await page.WaitForURLAsync("**/subcase_new.asp*");
await page.Locator("#sub-owner").FillAsync(Runtime.Text("owner"));
await page.Locator("#sub-title").FillAsync("Valve");
// tst-name: Save sub case
await page.Locator("#sub-save").ClickAsync();
await page.WaitForURLAsync("**/case.asp?id=*&sub=*");