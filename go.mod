module kittenclaws

go 1.27

require (
	cloud.google.com/go/firestore v1.30.0
	github.com/GoogleCloudPlatform/functions-framework-go v1.9.3
	google.golang.org/api v0.319.0
	google.golang.org/grpc v1.86.0
	github.com/google/uuid v1.6.0
	github.com/santhosh-tekuri/jsonschema/v6 v6.0.3
	github.com/stretchr/testify v1.12.1
	go.opentelemetry.io/contrib/bridges/otelslog v0.21.1
	go.opentelemetry.io/otel v1.48.0
	go.opentelemetry.io/otel/exporters/otlp/otlplog/otlploghttp v0.24.0
	go.opentelemetry.io/otel/exporters/stdout/stdoutlog v0.23.0
	go.opentelemetry.io/otel/log v1.48.0
	go.opentelemetry.io/otel/sdk v1.48.0
	go.opentelemetry.io/otel/sdk/log v1.48.0
	go.opentelemetry.io/otel/trace v1.48.0
	golang.org/x/text v0.45.0
)
