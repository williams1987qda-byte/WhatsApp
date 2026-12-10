# Signal inline translation

This build applies [signal-client.patch](signal-client.patch) to [Signal Desktop at c1bd1e3](https://github.com/signalapp/Signal-Desktop/tree/c1bd1e308ca5339577d55b7380f183ab3040bdcc). The upstream source and the patch are provided under AGPL-3.0-only. The custom client uses a separate Signal profile and is built by the [Windows workflow](../.github/workflows/signal-inline-windows.yml).

The client displays translations below eligible inbound text when automatic translation is enabled. It replaces a draft only when the active conversation and draft still match. Sending remains a separate action. The client connects to ChatTranslator over a local Windows named pipe, and ChatTranslator makes the request to the user's configured translation provider. No provider key is included in this repository.
