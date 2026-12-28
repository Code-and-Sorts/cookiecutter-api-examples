// Package function is the Cloud Run function; deploy it with --entry-point api.
package function

import (
	"context"
	"errors"
	"net/http"
	"os"

	"cloud.google.com/go/firestore"
	"github.com/GoogleCloudPlatform/functions-framework-go/functions"

	"kittenclaws/controllers"
	"kittenclaws/handlers"
	"kittenclaws/repositories"
	"kittenclaws/services"
	"kittenclaws/utils"
)

func init() {
	logs, err := utils.SetupLogging(context.Background())
	utils.ExitOnError("Failed to set up logging", err)
	utils.ShutdownOnSignal(logs)
	functions.HTTP("api", utils.FlushLogsAfter(logs, newAPI()).ServeHTTP)
}

func newAPI() http.Handler {
	validator, err := services.NewSchemaValidator(controllers.RequestSchemas())
	utils.ExitOnError("Failed to initialize schema validator", err)
	client := newFirestoreClient()

	router := handlers.NewRouter()
	handlers.RegisterHealthRoute(router)
	{
		collection := client.Collection(utils.Getenv("FIRESTORE_COLLECTION_ANIMALS", "animals"))
		repository := repositories.NewCatRepository(repositories.Container{CollectionRef: collection, Client: client})
		controller := controllers.NewCatController(services.NewCatService(repository), validator)
		handlers.RegisterCatRoutes(router, controller)
	}
	{
		collection := client.Collection(utils.Getenv("FIRESTORE_COLLECTION_ANIMALS", "animals"))
		repository := repositories.NewDogRepository(repositories.Container{CollectionRef: collection, Client: client})
		controller := controllers.NewDogController(services.NewDogService(repository), validator)
		handlers.RegisterDogRoutes(router, controller)
	}

	return handlers.Middleware(router)
}

func newFirestoreClient() *firestore.Client {
	projectID := os.Getenv("GCP_PROJECT_ID")
	if projectID == "" {
		utils.ExitOnError("Missing settings", errors.New("GCP_PROJECT_ID is required"))
	}
	databaseName := utils.Getenv("FIRESTORE_DATABASE", firestore.DefaultDatabaseID)

	client, err := firestore.NewClientWithDatabase(context.Background(), projectID, databaseName)
	utils.ExitOnError("Failed to create Firestore client", err)
	return client
}
