# Контроль качества карт СМП

.NET 8, правила, ONNX, АРМ бригады и разметки. Сборка из корня — `dotnet build service/src/SmpValidator.Web`. Для нейросети отдельно нужны model.onnx и vocab.txt в AiModel. Для локального запуска из папки SmpValidator.Web используйте `dotnet run --no-launch-profile -- --urls http://127.0.0.1:51872`. Без авторизации, только для локального показа.

Карты и веса хранятся отдельно.

На полной локальной копии прошли 43 из 44 тестов. Результаты ONNX в C# расходятся с эталоном Python.

## Docker Compose

Задайте переменную окружения `ADMIN_KEY` и выполните `docker compose up -d --build`. Откройте http://127.0.0.1:5080. Для запуска с моделью положите `model.onnx`, `vocab.txt` и `labels.json` в `deploy/model/`.
