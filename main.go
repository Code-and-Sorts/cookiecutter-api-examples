package main

import (
	"context"
	"errors"
	"log/slog"
	"net/http"
	"os"

	"github.com/Azure/azure-sdk-for-go/sdk/data/azcosmos"

	"kittenclaws/controllers"
	"kittenclaws/handlers"
	"kittenclaws/repositories"
	"kittenclaws/services"
	"kittenclaws/utils"
)

func main() {
	logs, err := utils.SetupLogging(context.Background())
	utils.ExitOnError("Failed to set up logging", err)
	utils.ShutdownOnSignal(logs)
	validator := newValidator()
	client, databaseName := newCosmosClient()

	router := handlers.NewRouter()
	handlers.RegisterHealthRoute(router)
	{
		container := cosmosContainer(client, databaseName, "CosmosDbContainerName_Animals", "animals")
		repository := repositories.NewCatRepository(container)
		controller := controllers.NewCatController(services.NewCatService(repository), validator)
		handlers.RegisterCatRoutes(router, controller)
	}
	{
		container := cosmosContainer(client, databaseName, "CosmosDbContainerName_Animals", "animals")
		repository := repositories.NewDogRepository(container)
		controller := controllers.NewDogController(services.NewDogService(repository), validator)
		handlers.RegisterDogRoutes(router, controller)
	}

	// The Functions host forwards requests to the port it passes in FUNCTIONS_CUSTOMHANDLER_PORT.
	listenAddr := ":" + utils.Getenv("FUNCTIONS_CUSTOMHANDLER_PORT", "80")

	slog.Info("Listening for requests", "address", listenAddr)
	utils.ExitOnError("Server stopped", http.ListenAndServe(listenAddr, handlers.Middleware(router)))
}

func newCosmosClient() (*azcosmos.Client, string) {
	endpoint := os.Getenv("CosmosDbEndpoint")
	databaseName := os.Getenv("CosmosDbDatabaseName")
	if endpoint == "" || databaseName == "" {
		utils.ExitOnError("Missing settings", errors.New("CosmosDbEndpoint and CosmosDbDatabaseName are required"))
	}

	client, err := repositories.NewCosmosClient(endpoint, os.Getenv("CosmosDbKey"), repositories.CosmosClientOptions())
	utils.ExitOnError("Failed to create Cosmos DB client", err)

	return client, databaseName
}

func cosmosContainer(client *azcosmos.Client, databaseName, setting, defaultName string) *azcosmos.ContainerClient {
	name := utils.Getenv(setting, defaultName)
	container, err := client.NewContainer(databaseName, name)
	utils.ExitOnError("Failed to open Cosmos DB container "+name, err)
	return container
}

func newValidator() services.SchemaValidator {
	validator, err := services.NewSchemaValidator(controllers.RequestSchemas())
	utils.ExitOnError("Failed to initialize schema validator", err)
	return validator
}
