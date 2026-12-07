# WhatsApp Translator

Windows desktop prototype built with Electron.

## Current functionality
- Separate persistent WhatsApp Web sessions per added account.
- Account switching in a desktop shell.
- Manual text translation (English/Chinese and Spanish/Chinese) using MyMemory's public translation endpoint.
- Windows NSIS installer build through GitHub Actions.

## Important limitations
- This build does **not** automatically read or translate WhatsApp chat bubbles.
- WhatsApp Web login and multi-session behavior must be tested against current WhatsApp policies and app behavior.
- Translation is manual: paste text into the translation box.
- No messages are sent automatically.

## Build
`npm install` then `npm run dist` on Windows, or run the GitHub Actions workflow.
