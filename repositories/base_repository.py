import uuid
from google.api_core.retry_async import AsyncRetry
from google.cloud.firestore import DELETE_FIELD, AsyncCollectionReference, DocumentSnapshot, FieldFilter, LastUpdateOption
from google.cloud.firestore_v1.field_path import FieldPath
from typing import ClassVar, List
from models import BaseResponse, generate_utc_timestamp
from errors import NotFoundError

type _Version = DocumentSnapshot

_CREATION_FIELDS = ("createdTimestamp", "createdBy")


def _user_fields(user_id: str | None, *fields: str) -> dict:
    return {field: user_id for field in fields} if user_id else {}

# The SDK retries for up to 300 s by default; keep each call inside the request deadline.
FIRESTORE_CALL_OPTIONS = {
    "retry": AsyncRetry(initial=0.1, maximum=1.0, multiplier=2.0, timeout=5.0),
    "timeout": 3.0,
}


class BaseRepository[ResponseT: BaseResponse]:
    """Protected so each resource repository exposes only its enabled operations."""

    resource_name: ClassVar[str]
    response_model: ClassVar[type[BaseResponse]]

    def __init__(self, collection: AsyncCollectionReference):
        self.collection = collection

    def _not_found(self, item_id: str) -> NotFoundError:
        return NotFoundError.for_item(self.resource_name, item_id)

    async def _get_stored(self, item_id: str, *, for_write: bool = False) -> tuple[dict, _Version]:
        doc = await self.collection.document(item_id).get(**FIRESTORE_CALL_OPTIONS)
        if not doc.exists:
            raise self._not_found(item_id)

        data = doc.to_dict()
        if data.get('isDeleted', False):
            raise self._not_found(item_id)

        return data, doc

    async def _write(self, record: dict, version: _Version | None = None) -> None:
        """Only create omits the version captured by the read."""
        ref = self.collection.document(record["id"])
        if version is None:
            await ref.create(record, **FIRESTORE_CALL_OPTIONS)
            return
        fields = {FieldPath(key).to_api_repr(): value for key, value in record.items()}
        for key in version.to_dict().keys() - record.keys():
            fields[FieldPath(key).to_api_repr()] = DELETE_FIELD
        await ref.update(fields, option=LastUpdateOption(version.update_time), **FIRESTORE_CALL_OPTIONS)

    async def _get_by_id(self, item_id: str) -> ResponseT:
        stored, _ = await self._get_stored(item_id)
        return self.response_model.model_validate(stored)

    async def _get_list(self, limit: int) -> List[ResponseT]:
        limit = int(limit)
        query = self.collection.where(filter=FieldFilter("isDeleted", "==", False)).limit(limit)
        items = []
        async for doc in query.stream(**FIRESTORE_CALL_OPTIONS):
            items.append(self.response_model.model_validate(doc.to_dict()))
        return items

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
        doc_ref = self.collection.document(item_id)
        doc = await doc_ref.get(**FIRESTORE_CALL_OPTIONS)

        if not doc.exists or doc.to_dict().get('isDeleted', False):
            raise self._not_found(item_id)

        await doc_ref.update(
            {'isDeleted': True, 'updatedTimestamp': generate_utc_timestamp(), 'updatedBy': user_id or DELETE_FIELD},
            option=LastUpdateOption(doc.update_time),
            **FIRESTORE_CALL_OPTIONS
        )
