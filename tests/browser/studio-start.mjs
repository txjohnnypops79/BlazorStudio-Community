// The start window opens by itself when nothing is open, and then it covers the Start button.
export async function openStartWindow(page) {
  const welcome = page.locator('.ws-welcome');
  if (!await welcome.isVisible()) await page.getByRole('button', { name: 'Start', exact: true }).click();
  await welcome.waitFor();
}
