package main

import (
	"context"

	"github.com/aws/aws-lambda-go/events"
	"github.com/aws/aws-lambda-go/lambda"
	awsconfig "github.com/aws/aws-sdk-go-v2/config"
	"github.com/aws/aws-sdk-go-v2/service/dynamodb"

	"kittenclaws/controllers"
	"kittenclaws/handlers"
	"kittenclaws/repositories"
	"kittenclaws/services"
	"kittenclaws/utils"
)

func main() {
	logs, err := utils.SetupLogging(context.Background())
	utils.ExitOnError("Failed to set up logging", err)
	validator := newValidator()
	cfg, err := awsconfig.LoadDefaultConfig(context.Background())
	utils.ExitOnError("Failed to load AWS config", err)
	client := dynamodb.NewFromConfig(cfg)

	router := handlers.NewRouter()
	handlers.RegisterHealthRoute(router)
	{
		table := utils.Getenv("DYNAMODB_TABLE_NAME_ANIMALS", "animals")
		repository := repositories.NewCatRepository(repositories.Container{Client: client, TableName: table})
		controller := controllers.NewCatController(services.NewCatService(repository), validator)
		handlers.RegisterCatRoutes(router, controller)
	}
	{
		table := utils.Getenv("DYNAMODB_TABLE_NAME_ANIMALS", "animals")
		repository := repositories.NewDogRepository(repositories.Container{Client: client, TableName: table})
		controller := controllers.NewDogController(services.NewDogService(repository), validator)
		handlers.RegisterDogRoutes(router, controller)
	}

	// Lambda freezes the process between invocations, so each one flushes its logs before returning.
	lambda.Start(func(ctx context.Context, request events.APIGatewayProxyRequest) (events.APIGatewayProxyResponse, error) {
		defer utils.FlushLogs(ctx, logs)
		return router.ServeRequest(ctx, request)
	})
}

func newValidator() services.SchemaValidator {
	validator, err := services.NewSchemaValidator(controllers.RequestSchemas())
	utils.ExitOnError("Failed to initialize schema validator", err)
	return validator
}
