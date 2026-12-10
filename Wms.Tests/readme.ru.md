# Wms.Tests

[Оригинал на английском](README.md)

`Wms.Tests` — единственный проект автоматических тестов. Он использует xUnit.
[Стратегия тестирования](../.specify/memory/architecture.ru.md#стратегия-тестирования)
определяет, когда нужен тест и как ограничить объём проверки.

Выполняйте команды из корня репозитория в Windows. Нужны .NET SDK проекта
и экземпляр SQL Server LocalDB `MSSQLLocalDB`. Тесты с SQL создают временную
базу с уникальным именем, применяют миграции и удаляют базу при очистке
тестовой фикстуры.

Сборки и тесты запускает разработчик. Codex выполняет их по явной просьбе.
Для запуска отдельного теста подставьте имя метода вместо `<TestMethodName>`.

```powershell
dotnet test Wms.Tests/Wms.Tests.csproj --filter "FullyQualifiedName~<TestMethodName>"
```

Для согласованного запуска полного набора используйте следующую команду.

```powershell
dotnet test Wms.Tests/Wms.Tests.csproj
```
