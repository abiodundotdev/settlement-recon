.PHONY: build test pack sample kafka-up kafka-down

build:
	dotnet build

test:
	dotnet test

pack:
	dotnet pack src/SettlementRecon -c Release -o nupkg

sample:
	dotnet run --project src/SettlementRecon -- --provider samples/provider.csv --ledger samples/ledger.csv

kafka-up:
	docker compose up -d

kafka-down:
	docker compose down -v
