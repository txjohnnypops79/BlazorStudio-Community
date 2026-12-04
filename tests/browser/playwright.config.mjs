import { defineConfig } from '@playwright/test';
export default defineConfig({
  testDir: '.', testMatch: '*.spec.mjs', timeout: 60000, workers: 1,
  reporter: [['list'], ['junit', { outputFile: '../../artifacts/phase6-tests/browser.xml' }]],
  use: { baseURL: process.env.BLAZORSTUDIO_BROWSER_URL || 'http://127.0.0.1:5318', viewport: { width: 1280, height: 720 }, trace: 'retain-on-failure', screenshot: 'only-on-failure' },
  webServer: process.env.BLAZORSTUDIO_BROWSER_URL ? undefined : {
    command: 'dotnet run --no-build --no-launch-profile --project ../../samples/EmbeddedDesignerHost --urls http://127.0.0.1:5318',
    url: 'http://127.0.0.1:5318', reuseExistingServer: false, timeout: 60000,
    env: { ASPNETCORE_ENVIRONMENT: 'Development', Logging__LogLevel__Default: 'Warning' }
  }
});
