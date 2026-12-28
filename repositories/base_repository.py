import uuid
from contextlib import asynccontextmanager
from datetime import datetime, timedelta
import aioboto3
from boto3.dynamodb.conditions import Attr
from botocore.config import Config
from typing import ClassVar, List
from models import BaseResponse, generate_utc_timestamp
from errors import NotFoundError

type _Version = str

_CREATION_FIELDS = ("createdTimestamp", "createdBy")


def _user_fields(user_id: str | None, *fields: str) -> dict:
    return {field: user_id for field in fields} if user_id else {}

# Keep each DynamoDB call inside the request deadline.
DYNAMODB_CONFIG = Config(
    connect_timeout=1,
    read_timeout=2,
    retries={"total_max_attempts": 2, "mode": "standard"},
)


class BaseRepository[ResponseT: BaseResponse]:
    """Protected so each resource repository exposes only its enabled operations."""

    resource_name: ClassVar[str]
    response_model: ClassVar[type[BaseResponse]]

    def __init__(self, session: aioboto3.Session, table_name: str, region: str):
        self.session = session
        self.table_name = table_name
        self.region = region

    @asynccontextmanager
    async def _table(self):
        async with self.session.resource("dynamodb", region_name=self.region, config=DYNAMODB_CONFIG) as dynamodb:
            yield await dynamodb.Table(self.table_name)

    def _not_found(self, item_id: str) -> NotFoundError:
        return NotFoundError.for_item(self.resource_name, item_id)

    async def _get_stored(self, item_id: str, *, for_write: bool = False) -> tuple[dict, _Version]:
        async with self._table() as table:
            response = await table.get_item(Key={"id": item_id}, ConsistentRead=for_write)
        item = response.get("Item")

        if not item or item.get("isDeleted", False):
            raise self._not_found(item_id)

        return item, item["updatedTimestamp"]

    async def _write(self, record: dict, version: _Version | None = None) -> None:
        """Only create omits the version captured by the read."""
        async with self._table() as table:
            if version is None:
                await table.put_item(Item=record, ConditionExpression="attribute_not_exists(id)")
                return
            # The timestamp doubles as the version, even for two writes in one millisecond.
            if record["updatedTimestamp"] <= version:
                next_time = datetime.fromisoformat(version) + timedelta(milliseconds=1)
                record["updatedTimestamp"] = next_time.isoformat(timespec="milliseconds").replace("+00:00", "Z")
            await table.put_item(
                Item=record,
                ConditionExpression="updatedTimestamp = :version AND (attribute_not_exists(isDeleted) OR isDeleted = :live)",
                ExpressionAttributeValues={":version": version, ":live": False},
            )

    async def _get_by_id(self, item_id: str) -> ResponseT:
        stored, _ = await self._get_stored(item_id)
        return self.response_model.model_validate(stored)

    async def _get_list(self, limit: int) -> List[ResponseT]:
        limit = int(limit)
        # Scan's Limit counts items before the filter applies, so page until enough are found.
        items = []
        filter_exp = Attr("isDeleted").eq(False) | Attr("isDeleted").not_exists()
        async with self._table() as table:
            response = await table.scan(FilterExpression=filter_exp, Limit=limit)
            items.extend(response.get("Items", []))

            while response.get("LastEvaluatedKey") and len(items) < limit:
                response = await table.scan(
                    FilterExpression=filter_exp,
                    Limit=limit - len(items),
                    ExclusiveStartKey=response["LastEvaluatedKey"]
                )
                items.extend(response.get("Items", []))

        return [self.response_model.model_validate(item) for item in items[:limit]]

    async def _create(self, fields: dict, user_id: str | None = None) -> ResponseT:
        now = generate_utc_timestamp()
        record = {
            "id": str(uuid.uuid4()),
            **fields,
            "isDeleted": False,
            "createdTimestamp": now,
            "updatedTimestamp": now,
            **_user_fields(user_id, "createdBy", "updatedBy"),
        }
        await self._write(record)
        return self.response_model.model_validate(record)

    async def _update(self, item_id: str, changes: dict, user_id: str | None = None) -> ResponseT:
        stored, version = await self._get_stored(item_id, for_write=True)
        record = {
            **{key: value for key, value in stored.items() if key != "updatedBy"},
            **changes,
            "id": item_id,
            "updatedTimestamp": generate_utc_timestamp(),
            **_user_fields(user_id, "updatedBy"),
        }
        await self._write(record, version)
        return self.response_model.model_validate(record)

    async def _replace(self, item_id: str, fields: dict, user_id: str | None = None) -> ResponseT:
        stored, version = await self._get_stored(item_id, for_write=True)
        now = generate_utc_timestamp()
        record = {
            "id": item_id,
            **fields,
            "isDeleted": False,
            "createdTimestamp": now,
            **{field: stored[field] for field in _CREATION_FIELDS if stored.get(field)},
            "updatedTimestamp": now,
            **_user_fields(user_id, "updatedBy"),
        }
        await self._write(record, version)
        return self.response_model.model_validate(record)

    async def _delete(self, item_id: str, user_id: str | None = None) -> None:
        stored, version = await self._get_stored(item_id, for_write=True)
        stored.pop("updatedBy", None)
        stored.update(isDeleted=True, updatedTimestamp=generate_utc_timestamp(), **_user_fields(user_id, "updatedBy"))
        await self._write(stored, version)
